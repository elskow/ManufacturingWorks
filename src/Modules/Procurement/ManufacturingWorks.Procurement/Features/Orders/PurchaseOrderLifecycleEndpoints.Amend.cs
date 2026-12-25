using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal static partial class PurchaseOrderLifecycleEndpoints
{
    internal static async Task<IResult> Amend(
        Guid purchaseOrderId,
        AmendPurchaseOrderRequest body,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IApprovalWorkflow approvalWorkflow,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IItemCatalog items,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        var reason = Format.Text(body.Reason, "reason", 500, true);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An amendment requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderAmend, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (await database.GoodsReceipts.AnyAsync(
                x => x.TenantId == tenantId
                    && x.PurchaseOrderId == order.Id
                    && x.Status == GoodsReceiptStatuses.Posted,
                cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RECEIPTS_EXIST,
                "A purchase order with a goods receipt cannot be amended.",
                new Dictionary<string, string> { ["purchaseOrderId"] = order.Id.ToString() });
        }

        if (order.Status is not (PurchaseOrderStatuses.Approved
            or PurchaseOrderStatuses.Issued
            or PurchaseOrderStatuses.PartiallyReceived))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A purchase order in {order.Status} cannot be amended.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var lineIds = lines.Select(x => x.Id).ToList();
        var returnedByLine = await database.PurchaseReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && lineIds.Contains(x.PurchaseOrderLineId)
                && database.PurchaseReturns.Any(header =>
                    header.TenantId == tenantId
                    && header.Id == x.PurchaseReturnId
                    && header.Status == PurchaseReturnStatuses.Completed))
            .GroupBy(x => x.PurchaseOrderLineId)
            .Select(group => new { LineId = group.Key, Quantity = group.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.LineId, x => x.Quantity, cancellationToken);
        var tracked = lines.ToDictionary(x => x.Id);
        var current = lines.ToDictionary(x => x.Id);
        var changed = new List<object>(body.Lines.Count);
        var requiresApproval = false;

        foreach (var edit in body.Lines)
        {
            if (!tracked.TryGetValue(edit.PurchaseOrderLineId, out var trackedLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = edit.PurchaseOrderLineId.ToString() });
            }

            var line = current[trackedLine.Id];
            var previousQuantity = line.OrderedQuantity;
            var previousPrice = line.UnitPrice;
            var updatedLine = line;

            if (edit.OrderedQuantity is not null)
            {
                var quantity = ProcurementFormat.ParseQuantity(edit.OrderedQuantity, "lines.orderedQuantity");

                if (!string.Equals(quantity.Uom, line.Uom, StringComparison.OrdinalIgnoreCase))
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_UOM_MISMATCH,
                        $"The ordered quantity is expressed in {quantity.Uom} but the purchase order line is in {line.Uom}.",
                        new Dictionary<string, string> { ["uom"] = line.Uom });
                }

                var accounted = Amounts.RoundQuantity(
                    line.ReceivedQuantity + line.CancelledQuantity + line.WaivedQuantity);
                var returned = returnedByLine.GetValueOrDefault(line.Id);
                var minimum = Amounts.RoundQuantity(Math.Max(accounted, returned));

                if (quantity.Value < minimum)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_QUANTITY_BELOW_RECEIVED,
                        "The ordered quantity cannot fall below the received, returned, cancelled, and waived quantity.",
                        new Dictionary<string, string>
                        {
                            ["purchaseOrderLineId"] = line.Id.ToString(),
                            ["minimum"] = minimum.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["received"] = line.ReceivedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["returned"] = returned.ToString("0.000000", CultureInfo.InvariantCulture)
                        });
                }

                updatedLine = updatedLine with { OrderedQuantity = quantity.Value };
                requiresApproval |= PurchaseOrderLifecycle.RequiresReapproval(previousQuantity, quantity.Value);
            }

            if (edit.UnitPrice is not null)
            {
                var price = ProcurementFormat.ParseMoney(edit.UnitPrice, "lines.unitPrice");
                ProcurementFormat.EnsureCurrency(price.Amount, price.Currency, order.Currency, "lines.unitPrice.currency");
                updatedLine = updatedLine with
                {
                    UnitPrice = price.Amount,
                    PriceSource = ProcurementPriceSources.Manual,
                    PriceReferenceId = null
                };
                requiresApproval |= PurchaseOrderLifecycle.RequiresReapproval(previousPrice, price.Amount);
            }

            if (edit.PromisedDate is { } promisedDate)
            {
                updatedLine = updatedLine with { PromisedDate = Format.EnsureDate(promisedDate, "lines.promisedDate") };
            }

            database.Entry(trackedLine).CurrentValues.SetValues(updatedLine);
            current[trackedLine.Id] = updatedLine;

            changed.Add(new
            {
                purchaseOrderLineId = line.Id,
                previousQuantity,
                newQuantity = updatedLine.OrderedQuantity,
                previousUnitPrice = previousPrice,
                newUnitPrice = updatedLine.UnitPrice,
                priceSource = updatedLine.PriceSource,
                priceReferenceId = updatedLine.PriceReferenceId,
                promisedDate = updatedLine.PromisedDate
            });
        }

        var finalLines = lines.Select(line => current[line.Id]).ToList();

        var amendedSnapshots = await items.GetMany(
            tenantId,
            finalLines.Select(x => x.ItemId).Distinct().ToArray(),
            cancellationToken);
        var amendedBaseUoms = amendedSnapshots.ToDictionary(x => x.ItemId, x => x.BaseUom);

        await PurchaseOrderSourceResolver.EnsureAmendmentWithinSourceAsync(
            database,
            tenantId,
            order,
            finalLines,
            amendedBaseUoms,
            uomConverter,
            cancellationToken);

        var orderedTotal = Amounts.RoundMoney(finalLines.Sum(x => x.OrderedQuantity * x.UnitPrice));
        ApprovalInstanceSnapshot? opened = null;

        if (requiresApproval)
        {
            var approvalDate = DateOnly.FromDateTime(now.UtcDateTime);
            var decision = await approvalWorkflow.Decide(
                new ApprovalQuery(
                    order.LegalEntityId,
                    "purchase_order",
                    orderedTotal,
                    approvalDate),
                cancellationToken);

            if (decision.RequiresApproval)
            {
                opened = await approvalWorkflow.Open(
                    "purchase_order",
                    order.LegalEntityId,
                    order.Id,
                    orderedTotal,
                    order.Currency,
                    approvalDate,
                    cancellationToken)
                    ?? throw new Rejection(
                        RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                        "The approval configuration changed while opening the purchase order approval instance.");
            }
        }

        var status = opened is null ? order.Status : PurchaseOrderStatuses.PendingApproval;
        var approvalInstanceId = opened?.InstanceId ?? order.ApprovalInstanceId;
        var approvalInstanceNumber = opened?.InstanceNumber ?? order.ApprovalInstanceNumber;
        var version = order.Version + 1;

        var updated = order with
        {
            Version = version,
            Status = status,
            ApprovalInstanceId = approvalInstanceId,
            ApprovalInstanceNumber = approvalInstanceNumber,
            OrderedTotal = orderedTotal,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        database.ApprovalActions.Add(new ApprovalAction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = order.LegalEntityId,
            EntityType = "PurchaseOrder",
            EntityId = order.Id,
            EntityVersion = version,
            Action = "amended",
            ActorUserId = session.UserId,
            Reason = reason,
            ApprovalInstanceId = approvalInstanceId,
            CreatedAt = now
        });

        database.PurchaseOrderVersions.Add(new PurchaseOrderVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PurchaseOrderId = order.Id,
            Version = version,
            Status = status,
            Reason = reason,
            LinesJson = PurchaseOrderQueries.Snapshot(finalLines),
            ActorUserId = session.UserId,
            CreatedAt = now
        });

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "PurchaseOrderAmended",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    purchaseOrderId = order.Id,
                    version,
                    previousVersion = order.Version,
                    reason,
                    requiresApproval = opened is not null,
                    priceOrQuantityIncreased = requiresApproval,
                    status,
                    approvalInstanceId,
                    approvalInstanceNumber,
                    changedLines = changed
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "amended",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new
                {
                    version = order.Version,
                    status = order.Status,
                    order.OrderedTotal,
                    order.ApprovalInstanceId,
                    order.ApprovalInstanceNumber
                },
                new
                {
                    version,
                    status,
                    orderedTotal,
                    approvalInstanceId,
                    approvalInstanceNumber,
                    reason
                }),
            cancellationToken);

        context.SetVersionHeader(version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
