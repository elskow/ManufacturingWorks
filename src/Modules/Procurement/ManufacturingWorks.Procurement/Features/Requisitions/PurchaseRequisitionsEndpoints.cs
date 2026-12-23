using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseRequisitionsEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IPriceResolver priceResolver,
        ILegalEntityDirectory legalEntities,
        IDepartmentDirectory departments,
        IDocumentNumbering numbering,
        IApprovalWorkflow approvalWorkflow,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CreatePurchaseRequisitionRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionManage, body.LegalEntityId, cancellationToken);

        var requisitionId = Guid.NewGuid();
        var prepared = await PrepareAsync(
            tenantId,
            body.LegalEntityId,
            body.DepartmentId,
            body.RequiredDate,
            body.PeggedDemandRef,
            body.Lines,
            requisitionId,
            items,
            priceResolver,
            legalEntities,
            departments,
            uomConverter,
            now,
            cancellationToken);
        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Procurement", "purchase_requisition", body.LegalEntityId),
            cancellationToken);
        var approval = await approvalWorkflow.OpenRequired(
            "purchase_requisition",
            body.LegalEntityId,
            requisitionId,
            prepared.Total,
            prepared.Currency,
            DateOnly.FromDateTime(now.UtcDateTime),
            cancellationToken);
        var requisition = new PurchaseRequisition
        {
            Id = requisitionId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = body.LegalEntityId,
            DepartmentId = body.DepartmentId,
            RequesterId = session.UserId,
            Status = PurchaseRequisitionStatuses.Submitted,
            RequiredDate = prepared.RequiredDate,
            Source = ProcurementSources.Manual,
            PeggedDemandRef = prepared.PeggedDemandRef,
            EstimatedTotal = prepared.Total,
            Currency = prepared.Currency,
            ApprovalInstanceId = approval.InstanceId,
            ApprovalInstanceNumber = approval.InstanceNumber,
            RejectionReason = null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var lines = prepared.Lines;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.PurchaseRequisitions.Add(requisition);
        database.PurchaseRequisitionLines.AddRange(lines);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "PurchaseRequisition",
                requisition.Id,
                requisition.LegalEntityId,
                null,
                new
                {
                    requisition.DocumentNumber,
                    requisition.DepartmentId,
                    lineCount = lines.Count,
                    requisition.EstimatedTotal,
                }),
            cancellationToken);

        context.SetVersionHeader(requisition.Version);
        return Results.Created(
            $"/api/v1/purchase-requisitions/{requisition.Id}",
            PurchaseRequisitionQueries.View(requisition, lines));
    }

    internal static async Task<IResult> Approve(
        Guid purchaseRequisitionId,
        PurchaseRequisitionDecisionRequest body,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IApprovalWorkflow approvalWorkflow,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        var decision = (body.Decision ?? "").Trim().ToLowerInvariant();

        if (decision is not ("approved" or "rejected"))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The decision must be approved or rejected.",
                new Dictionary<string, string> { ["decision"] = "approved or rejected." });
        }

        var reason = Format.Text(body.Reason, "reason", 500, false);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var requisition = await PurchaseRequisitionQueries.LockAsync(
            database,
            tenantId,
            purchaseRequisitionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase requisition matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionApprove, requisition.LegalEntityId, cancellationToken);

        request.RequireVersion(requisition.Version);

        if (!string.Equals(requisition.Status, PurchaseRequisitionStatuses.Submitted, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_REQUISITION_TRANSITION_INVALID,
                $"A purchase requisition in {requisition.Status} cannot be decided.");
        }

        if (requisition.RequesterId == session.UserId)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "The requester cannot approve the own purchase requisition.");
        }

        if (requisition.ApprovalInstanceId is not { } instanceId)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "The purchase requisition has no open approval instance.");
        }

        var instance = decision == "approved"
            ? await approvalWorkflow.Approve(instanceId, reason.Length == 0 ? null : reason, cancellationToken)
            : await approvalWorkflow.Reject(instanceId, reason, cancellationToken);
        var finalApproved = string.Equals(instance.Status, "approved", StringComparison.Ordinal);
        var finalRejected = string.Equals(instance.Status, "rejected", StringComparison.Ordinal);
        var updated = requisition with
        {
            Version = requisition.Version + 1,
            Status = finalApproved
                ? PurchaseRequisitionStatuses.Approved
                : finalRejected
                    ? PurchaseRequisitionStatuses.Rejected
                    : PurchaseRequisitionStatuses.Submitted,
            ApprovalInstanceId = finalRejected ? null : instance.InstanceId,
            ApprovalInstanceNumber = instance.InstanceNumber,
            RejectionReason = decision == "rejected" ? reason : null,
            UpdatedAt = now,
        };

        database.Entry(requisition).CurrentValues.SetValues(updated);

        database.ApprovalActions.Add(new ApprovalAction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = requisition.LegalEntityId,
            EntityType = "PurchaseRequisition",
            EntityId = requisition.Id,
            EntityVersion = updated.Version,
            Action = decision,
            ActorUserId = session.UserId,
            Reason = reason.Length == 0 ? null : reason,
            ApprovalInstanceId = instance.InstanceId,
            CreatedAt = now,
        });

        var eventId = Guid.NewGuid();

        if (finalApproved)
        {
            var lines = await PurchaseRequisitionQueries.LinesAsync(
                database,
                tenantId,
                requisition.Id,
                cancellationToken);

            Outbox.Add(
                database,
                Outbox.Create(
                    tenantId,
                    eventId,
                    "PurchaseRequisitionApproved",
                    new
                    {
                        eventId,
                        tenantId,
                        occurredAt = now,
                        requisitionId = requisition.Id,
                        requisition.DocumentNumber,
                        requisition.LegalEntityId,
                        requisition.PeggedDemandRef,
                        lines = lines.Select(x => new
                        {
                            x.ItemId,
                            quantity = x.Quantity,
                            unitOfMeasure = x.Uom,
                            needDate = x.NeedDate,
                        }),
                    },
                    now,
                    correlationId));
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                decision,
                "PurchaseRequisition",
                requisition.Id,
                requisition.LegalEntityId,
                new
                {
                    status = requisition.Status,
                    requisition.ApprovalInstanceId,
                    requisition.ApprovalInstanceNumber,
                },
                new
                {
                    status = updated.Status,
                    updated.ApprovalInstanceId,
                    updated.ApprovalInstanceNumber,
                    reason,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseRequisitionQueries.ViewAsync(database, tenantId, requisition.Id, cancellationToken));
    }

    internal static async Task<IResult> Submit(
        Guid purchaseRequisitionId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IApprovalWorkflow approvalWorkflow,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var requisition = await PurchaseRequisitionQueries.LockAsync(
            database,
            tenantId,
            purchaseRequisitionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase requisition matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionManage, requisition.LegalEntityId, cancellationToken);

        request.RequireVersion(requisition.Version);

        if (!string.Equals(requisition.Status, PurchaseRequisitionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_REQUISITION_TRANSITION_INVALID,
                $"A purchase requisition in {requisition.Status} cannot be submitted.");
        }

        var approval = await approvalWorkflow.OpenRequired(
            "purchase_requisition",
            requisition.LegalEntityId,
            requisition.Id,
            requisition.EstimatedTotal,
            requisition.Currency,
            DateOnly.FromDateTime(now.UtcDateTime),
            cancellationToken);
        var updated = requisition with
        {
            Version = requisition.Version + 1,
            Status = PurchaseRequisitionStatuses.Submitted,
            RejectionReason = null,
            ApprovalInstanceId = approval.InstanceId,
            ApprovalInstanceNumber = approval.InstanceNumber,
            UpdatedAt = now,
        };

        database.Entry(requisition).CurrentValues.SetValues(updated);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "submitted",
                "PurchaseRequisition",
                requisition.Id,
                requisition.LegalEntityId,
                new
                {
                    status = requisition.Status,
                    version = requisition.Version,
                    requisition.ApprovalInstanceId,
                    requisition.ApprovalInstanceNumber,
                },
                new
                {
                    status = updated.Status,
                    version = updated.Version,
                    updated.ApprovalInstanceId,
                    updated.ApprovalInstanceNumber,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseRequisitionQueries.ViewAsync(database, tenantId, requisition.Id, cancellationToken));
    }

    internal static async Task<IResult> Revise(
        Guid purchaseRequisitionId,
        CreatePurchaseRequisitionRequest body,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IPriceResolver priceResolver,
        ILegalEntityDirectory legalEntities,
        IDepartmentDirectory departments,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase requisition body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var requisition = await PurchaseRequisitionQueries.LockAsync(
            database,
            tenantId,
            purchaseRequisitionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase requisition matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionManage, requisition.LegalEntityId, cancellationToken);
        request.RequireVersion(requisition.Version);

        if (body.LegalEntityId != requisition.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase requisition cannot move to another legal entity.",
                new Dictionary<string, string> { ["legalEntityId"] = requisition.LegalEntityId.ToString() });
        }

        if (requisition.Status is not (PurchaseRequisitionStatuses.Draft or PurchaseRequisitionStatuses.Rejected))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_REQUISITION_TRANSITION_INVALID,
                $"A purchase requisition in {requisition.Status} cannot be revised.");
        }

        var prepared = await PrepareAsync(
            tenantId,
            body.LegalEntityId,
            body.DepartmentId,
            body.RequiredDate,
            body.PeggedDemandRef,
            body.Lines,
            requisition.Id,
            items,
            priceResolver,
            legalEntities,
            departments,
            uomConverter,
            now,
            cancellationToken);

        var existingLines = await database.PurchaseRequisitionLines
            .Where(x => x.TenantId == tenantId && x.PurchaseRequisitionId == requisition.Id)
            .ToListAsync(cancellationToken);
        database.PurchaseRequisitionLines.RemoveRange(existingLines);
        database.PurchaseRequisitionLines.AddRange(prepared.Lines);

        var updated = requisition with
        {
            Version = requisition.Version + 1,
            Status = PurchaseRequisitionStatuses.Draft,
            DepartmentId = body.DepartmentId,
            RequiredDate = prepared.RequiredDate,
            PeggedDemandRef = prepared.PeggedDemandRef,
            EstimatedTotal = prepared.Total,
            Currency = prepared.Currency,
            ApprovalInstanceId = null,
            ApprovalInstanceNumber = 0,
            RejectionReason = null,
            UpdatedAt = now,
        };
        database.Entry(requisition).CurrentValues.SetValues(updated);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "revised",
                "PurchaseRequisition",
                requisition.Id,
                requisition.LegalEntityId,
                new
                {
                    status = requisition.Status,
                    version = requisition.Version,
                    requisition.DepartmentId,
                    requisition.RequiredDate,
                    requisition.EstimatedTotal,
                    requisition.RejectionReason,
                    requisition.ApprovalInstanceId,
                    requisition.ApprovalInstanceNumber,
                    lineCount = existingLines.Count,
                },
                new
                {
                    updated.Status,
                    updated.Version,
                    updated.DepartmentId,
                    updated.RequiredDate,
                    updated.EstimatedTotal,
                    updated.RejectionReason,
                    updated.ApprovalInstanceId,
                    updated.ApprovalInstanceNumber,
                    lineCount = prepared.Lines.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseRequisitionQueries.ViewAsync(database, tenantId, requisition.Id, cancellationToken));
    }

    internal static async Task<IResult> Cancel(
        Guid purchaseRequisitionId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var requisition = await PurchaseRequisitionQueries.LockAsync(
            database,
            tenantId,
            purchaseRequisitionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase requisition matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionManage, requisition.LegalEntityId, cancellationToken);
        request.RequireVersion(requisition.Version);

        if (requisition.Status is not (PurchaseRequisitionStatuses.Draft or PurchaseRequisitionStatuses.Rejected))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_REQUISITION_TRANSITION_INVALID,
                $"A purchase requisition in {requisition.Status} cannot be cancelled.");
        }

        var updated = requisition with
        {
            Version = requisition.Version + 1,
            Status = PurchaseRequisitionStatuses.Cancelled,
            ApprovalInstanceId = null,
            ApprovalInstanceNumber = 0,
            RejectionReason = null,
            UpdatedAt = now,
        };
        database.Entry(requisition).CurrentValues.SetValues(updated);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "PurchaseRequisition",
                requisition.Id,
                requisition.LegalEntityId,
                new
                {
                    status = requisition.Status,
                    version = requisition.Version,
                    requisition.ApprovalInstanceId,
                    requisition.ApprovalInstanceNumber,
                    requisition.RejectionReason,
                },
                new
                {
                    updated.Status,
                    updated.Version,
                    updated.ApprovalInstanceId,
                    updated.ApprovalInstanceNumber,
                    updated.RejectionReason,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseRequisitionQueries.ViewAsync(database, tenantId, requisition.Id, cancellationToken));
    }

    private static async Task<PreparedRequisition> PrepareAsync(
        Guid tenantId,
        Guid legalEntityId,
        Guid? departmentId,
        DateOnly requestedRequiredDate,
        string? peggedDemandRef,
        IReadOnlyList<PurchaseRequisitionLinePayload>? lines,
        Guid requisitionId,
        IItemCatalog items,
        IPriceResolver priceResolver,
        ILegalEntityDirectory legalEntities,
        IDepartmentDirectory departments,
        IUomConverter converter,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entity = await legalEntities.Get(legalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        if (departmentId is { } selectedDepartment
            && !await departments.EnsureActiveAsync(tenantId, selectedDepartment, [legalEntityId], cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_DEPARTMENT_INVALID,
                "The requesting department is unknown, inactive, or belongs to another legal entity.",
                new Dictionary<string, string> { ["departmentId"] = "An active department of the legal entity is required." });
        }

        var pricingDate = ProcurementFormat.BusinessDate(entity.TimeZone, now);
        var requiredDate = Format.EnsureDate(requestedRequiredDate, "requiredDate");
        var headerPeggedDemand = Format.Text(peggedDemandRef, "peggedDemandRef", 128, false);

        if (lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase requisition requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var itemIds = lines.Select(x => x.ItemId).Distinct().ToArray();
        var purchasable = await ProcurementItems.LoadPurchasableAsync(items, tenantId, legalEntityId, itemIds, cancellationToken);
        var prepared = new List<PurchaseRequisitionLine>(lines.Count);
        var lineNumber = 1;

        foreach (var line in lines)
        {
            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var (_, _, baseQuantity) = await purchasable.EnsureAsync(
                converter,
                line.ItemId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            decimal unitPrice;
            string currency;
            var explicitPrice = line.UnitPrice ?? line.EstimatedUnitPrice;

            if (explicitPrice is not null)
            {
                var field = line.UnitPrice is not null ? "lines.unitPrice" : "lines.estimatedUnitPrice";
                var price = ProcurementFormat.ParseMoney(explicitPrice, field);
                ProcurementFormat.EnsureCurrency(price.Amount, price.Currency, entity.BaseCurrency, $"{field}.currency");
                unitPrice = ProcurementFormat.ConvertedUnitPrice(quantity.Value, baseQuantity.Value, price.Amount);
                currency = price.Currency;
            }
            else
            {
                var resolved = await ProcurementPricing.ResolvePurchaseAsync(
                    priceResolver,
                    new PriceQuery(
                        tenantId,
                        legalEntityId,
                        Guid.Empty,
                        line.ItemId,
                        pricingDate,
                        baseQuantity.Uom),
                    cancellationToken);
                ProcurementFormat.EnsureCurrency(resolved.UnitPrice, resolved.CurrencyCode, entity.BaseCurrency, "lines.estimatedUnitPrice.currency");
                unitPrice = resolved.UnitPrice;
                currency = entity.BaseCurrency;
            }

            prepared.Add(new PurchaseRequisitionLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PurchaseRequisitionId = requisitionId,
                LineNumber = lineNumber++,
                ItemId = line.ItemId,
                Quantity = baseQuantity.Value,
                Uom = baseQuantity.Uom,
                EstimatedUnitPrice = unitPrice,
                Currency = currency,
                NeedDate = line.NeedDate ?? requiredDate,
                PeggedDemandRef = Format.Text(line.PeggedDemandRef, "lines.peggedDemandRef", 128, false),
            });
        }

        var total = Amounts.RoundMoney(prepared.Sum(x => x.Quantity * x.EstimatedUnitPrice));

        return new PreparedRequisition(
            requiredDate,
            headerPeggedDemand.Length == 0 ? null : headerPeggedDemand,
            total,
            entity.BaseCurrency,
            prepared);
    }

    private sealed record PreparedRequisition(
        DateOnly RequiredDate,
        string? PeggedDemandRef,
        decimal Total,
        string Currency,
        List<PurchaseRequisitionLine> Lines);

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.PurchaseRequisitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            await scopeAuthorizer.Demand(ProcurementPermissions.Read, entity, cancellationToken);
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateEntityIds = await query
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntityIds = await scopeAuthorizer.AllowedLegalEntityIds(
                ProcurementPermissions.Read,
                candidateEntityIds,
                cancellationToken);
            query = query.Where(x => allowedEntityIds.Contains(x.LegalEntityId));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();
            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.PurchaseRequisitionLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.PurchaseRequisitionId))
                .ToListAsync(cancellationToken);

        var byRequisition = lineRows
            .GroupBy(x => x.PurchaseRequisitionId)
            .ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(requisition => PurchaseRequisitionQueries.View(
                requisition,
                byRequisition.GetValueOrDefault(requisition.Id, [])))
            .ToList();

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<PurchaseRequisitionView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid purchaseRequisitionId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        var requisition = await PurchaseRequisitionQueries.FindAsync(
            database,
            session.RequiredTenantId,
            purchaseRequisitionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase requisition matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, requisition.LegalEntityId, cancellationToken);

        var lines = await PurchaseRequisitionQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            purchaseRequisitionId,
            cancellationToken);

        context.SetVersionHeader(requisition.Version);
        return Results.Ok(PurchaseRequisitionQueries.View(requisition, lines));
    }
}
