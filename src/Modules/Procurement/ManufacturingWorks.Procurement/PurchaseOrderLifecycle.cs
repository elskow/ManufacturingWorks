using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseOrderLifecycle
{
    private static readonly IReadOnlyDictionary<string, string[]> Transitions =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [PurchaseOrderStatuses.Draft] = [PurchaseOrderStatuses.Submitted, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.Submitted] =
                [PurchaseOrderStatuses.PendingApproval, PurchaseOrderStatuses.Approved, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.PendingApproval] =
                [PurchaseOrderStatuses.Approved, PurchaseOrderStatuses.Rejected],
            [PurchaseOrderStatuses.Approved] = [PurchaseOrderStatuses.Issued, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.Issued] =
                [PurchaseOrderStatuses.PartiallyReceived, PurchaseOrderStatuses.FullyReceived, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.PartiallyReceived] =
                [PurchaseOrderStatuses.FullyReceived, PurchaseOrderStatuses.Closed, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.FullyReceived] = [PurchaseOrderStatuses.Closed],
            [PurchaseOrderStatuses.Rejected] = [],
            [PurchaseOrderStatuses.Cancelled] = [],
            [PurchaseOrderStatuses.Closed] = [],
        };

    internal static void EnsureTransition(string from, string to)
    {
        if (Transitions.TryGetValue(from, out var allowed) && allowed.Contains(to, StringComparer.Ordinal))
        {
            return;
        }

        throw new Rejection(
            "PROCUREMENT_PO_TRANSITION_INVALID",
            $"A purchase order cannot move from {from} to {to}.",
            new Dictionary<string, string> { ["status"] = from, ["targetStatus"] = to });
    }

    internal static bool RequiresReapproval(decimal previous, decimal updated) => updated > previous;
}

internal static class PurchaseOrderLifecycleEndpoints
{
    internal static async Task<IResult> Issue(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.OrderApprove);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        ProcurementRequest.RequireVersion(request, order.Version);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var approvalInstanceId = order.ApprovalInstanceId;

        if (order.Status != PurchaseOrderStatuses.Approved)
        {
            PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Approved);

            if (order.CreatedBy == session.UserId)
            {
                throw new Rejection(
                    "WORKFLOW_SELF_APPROVAL_FORBIDDEN",
                    "The creator cannot approve the own purchase order.");
            }

            approvalInstanceId ??= Guid.NewGuid();

            database.ApprovalActions.Add(new ApprovalAction
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = order.LegalEntityId,
                EntityType = "PurchaseOrder",
                EntityId = order.Id,
                EntityVersion = order.Version + 1,
                Action = "approved",
                ActorUserId = session.UserId,
                ApprovalInstanceId = approvalInstanceId,
                CreatedAt = now,
            });
        }

        PurchaseOrderLifecycle.EnsureTransition(PurchaseOrderStatuses.Approved, PurchaseOrderStatuses.Issued);

        var issuedStatus = PurchaseOrderStatuses.Issued;

        if (lines.Any(x => x.ReceivedQuantity > 0))
        {
            PurchaseOrderLifecycle.EnsureTransition(PurchaseOrderStatuses.Issued, PurchaseOrderStatuses.PartiallyReceived);
            issuedStatus = PurchaseOrderStatuses.PartiallyReceived;
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = issuedStatus,
            ApprovalInstanceId = approvalInstanceId,
            IssuedAt = order.IssuedAt ?? now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PurchaseOrderIssued",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    purchaseOrderId = order.Id,
                    version = updated.Version,
                    order.DocumentNumber,
                    order.SupplierId,
                    order.LegalEntityId,
                    order.Currency,
                    lines = lines.Select(x => new
                    {
                        x.ItemId,
                        orderedQuantity = x.OrderedQuantity,
                        unitPrice = x.UnitPrice,
                        promisedDate = x.PromisedDate,
                    }),
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "issued",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, updated.ApprovalInstanceId }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    internal static async Task<IResult> Amend(
        Guid purchaseOrderId,
        AmendPurchaseOrderRequest body,
        ProcurementDbContext database,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.OrderApprove);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor);

        var reason = ProcurementFormat.Text(body.Reason, "reason", 500, true);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "An amendment requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        ProcurementRequest.RequireVersion(request, order.Version);

        if (order.Status is not (PurchaseOrderStatuses.Approved
            or PurchaseOrderStatuses.Issued
            or PurchaseOrderStatuses.PartiallyReceived))
        {
            throw new Rejection(
                "PROCUREMENT_PO_TRANSITION_INVALID",
                $"A purchase order in {order.Status} cannot be amended.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var tracked = lines.ToDictionary(x => x.Id);
        var current = lines.ToDictionary(x => x.Id);
        var changed = new List<object>(body.Lines.Count);
        var requiresApproval = false;

        foreach (var edit in body.Lines)
        {
            if (!tracked.TryGetValue(edit.PurchaseOrderLineId, out var trackedLine))
            {
                throw new Rejection(
                    "PLATFORM_RESOURCE_NOT_FOUND",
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
                var accounted = ProcurementFormat.RoundQuantity(
                    line.ReceivedQuantity + line.CancelledQuantity + line.WaivedQuantity);

                if (quantity.Value < accounted)
                {
                    throw new Rejection(
                        "PROCUREMENT_QUANTITY_BELOW_RECEIVED",
                        "The ordered quantity cannot fall below the received, cancelled, and waived quantity.",
                        new Dictionary<string, string>
                        {
                            ["purchaseOrderLineId"] = line.Id.ToString(),
                            ["minimum"] = accounted.ToString("0.000000"),
                        });
                }

                updatedLine = updatedLine with { OrderedQuantity = quantity.Value };
                requiresApproval |= PurchaseOrderLifecycle.RequiresReapproval(previousQuantity, quantity.Value);
            }

            if (edit.UnitPrice is not null)
            {
                var price = ProcurementFormat.ParseMoney(edit.UnitPrice, "lines.unitPrice");
                ProcurementFormat.EnsureCurrency(price.Amount, price.Currency, order.Currency, "lines.unitPrice.currency");
                updatedLine = updatedLine with { UnitPrice = price.Amount };
                requiresApproval |= PurchaseOrderLifecycle.RequiresReapproval(previousPrice, price.Amount);
            }

            if (edit.PromisedDate is { } promisedDate)
            {
                updatedLine = updatedLine with { PromisedDate = ProcurementFormat.EnsureDate(promisedDate, "lines.promisedDate") };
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
                promisedDate = updatedLine.PromisedDate,
            });
        }

        var finalLines = lines.Select(line => current[line.Id]).ToList();
        var orderedTotal = ProcurementFormat.RoundMoney(finalLines.Sum(x => x.OrderedQuantity * x.UnitPrice));
        var status = requiresApproval ? PurchaseOrderStatuses.PendingApproval : order.Status;
        var approvalInstanceId = requiresApproval ? Guid.NewGuid() : order.ApprovalInstanceId;

        var version = order.Version + 1;

        var updated = order with
        {
            Version = version,
            Status = status,
            ApprovalInstanceId = approvalInstanceId,
            OrderedTotal = orderedTotal,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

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
            CreatedAt = now,
        });

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                    requiresApproval,
                    changedLines = changed,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "amended",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { version = order.Version, status = order.Status, order.OrderedTotal },
                new { version, status, orderedTotal, reason }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{version}\"";
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    internal static async Task<IResult> Cancel(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        ProcurementRequest.RequireVersion(request, order.Version);
        PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Cancelled);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var receivedLine = lines.FirstOrDefault(x => x.ReceivedQuantity > 0);

        if (receivedLine is not null && !session.Holds(ProcurementPermissions.OrderApprove))
        {
            throw new Rejection(
                "PROCUREMENT_WAIVE_REQUIRED",
                "Cancelling a purchase order that holds receipts requires the waive permission.",
                new Dictionary<string, string> { ["permission"] = ProcurementPermissions.OrderApprove });
        }

        foreach (var line in lines)
        {
            var remaining = PurchaseOrderQueries.Remaining(line);

            if (remaining <= 0)
            {
                continue;
            }

            var updatedLine = receivedLine is not null
                ? line with { WaivedQuantity = ProcurementFormat.RoundQuantity(line.WaivedQuantity + remaining) }
                : line with { CancelledQuantity = ProcurementFormat.RoundQuantity(line.CancelledQuantity + remaining) };

            database.Entry(line).CurrentValues.SetValues(updatedLine);
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = PurchaseOrderStatuses.Cancelled,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "cancelled",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, version = order.Version },
                new { status = updated.Status, version = updated.Version, waived = receivedLine is not null }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    internal static async Task<IResult> Waive(
        Guid purchaseOrderId,
        WaivePurchaseOrderRequest body,
        ProcurementDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.OrderApprove);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var reason = ProcurementFormat.Text(body.Reason, "reason", 500, true);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A waive requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        ProcurementRequest.RequireVersion(request, order.Version);

        if (order.Status is not (PurchaseOrderStatuses.Issued or PurchaseOrderStatuses.PartiallyReceived))
        {
            throw new Rejection(
                "PROCUREMENT_PO_TRANSITION_INVALID",
                $"A purchase order in {order.Status} cannot waive a remaining quantity.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var tracked = lines.ToDictionary(x => x.Id);
        var current = lines.ToDictionary(x => x.Id);

        foreach (var edit in body.Lines)
        {
            if (!tracked.TryGetValue(edit.PurchaseOrderLineId, out var trackedLine))
            {
                throw new Rejection(
                    "PLATFORM_RESOURCE_NOT_FOUND",
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = edit.PurchaseOrderLineId.ToString() });
            }

            var line = current[trackedLine.Id];
            var quantity = ProcurementFormat.ParseQuantity(edit.WaivedQuantity, "lines.waivedQuantity");
            var remaining = PurchaseOrderQueries.Remaining(line);

            if (quantity.Value > remaining)
            {
                throw new Rejection(
                    "PROCUREMENT_WAIVE_EXCEEDS_REMAINING",
                    "The waived quantity exceeds the remaining quantity of the line.",
                    new Dictionary<string, string>
                    {
                        ["purchaseOrderLineId"] = line.Id.ToString(),
                        ["remaining"] = remaining.ToString("0.000000"),
                    });
            }

            var updatedLine = line with
            {
                WaivedQuantity = ProcurementFormat.RoundQuantity(line.WaivedQuantity + quantity.Value),
            };

            database.Entry(trackedLine).CurrentValues.SetValues(updatedLine);
            current[trackedLine.Id] = updatedLine;
        }

        var updated = order with
        {
            Version = order.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        database.ApprovalActions.Add(new ApprovalAction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = order.LegalEntityId,
            EntityType = "PurchaseOrder",
            EntityId = order.Id,
            EntityVersion = updated.Version,
            Action = "waived",
            ActorUserId = session.UserId,
            Reason = reason,
            ApprovalInstanceId = order.ApprovalInstanceId,
            CreatedAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "waived",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { version = order.Version },
                new { version = updated.Version, reason }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    internal static async Task<IResult> Close(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.OrderApprove);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        ProcurementRequest.RequireVersion(request, order.Version);
        PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Closed);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);

        if (lines.Any(x => PurchaseOrderQueries.Remaining(x) > 0))
        {
            throw new Rejection(
                "PROCUREMENT_PO_NOT_CLOSABLE",
                "A purchase order closes only when received plus cancelled plus waived equals ordered on every line.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = PurchaseOrderStatuses.Closed,
            ClosedAt = now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PurchaseOrderClosed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    purchaseOrderId = order.Id,
                    order.DocumentNumber,
                    closedAt = now,
                    totals = new
                    {
                        ordered = lines.Sum(x => x.OrderedQuantity),
                        received = lines.Sum(x => x.ReceivedQuantity),
                        cancelled = lines.Sum(x => x.CancelledQuantity),
                        waived = lines.Sum(x => x.WaivedQuantity),
                    },
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "closed",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, version = order.Version },
                new { status = updated.Status, version = updated.Version, closedAt = now }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }
}
