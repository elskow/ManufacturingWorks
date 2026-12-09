using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseRequisitionQueries
{
    internal static Task<PurchaseRequisition?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        CancellationToken cancellationToken) =>
        database.PurchaseRequisitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == requisitionId,
                cancellationToken);

    internal static async Task<PurchaseRequisition?> LockAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.purchase_requisitions
            WHERE tenant_id = {tenantId} AND id = {requisitionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.PurchaseRequisitions
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == requisitionId,
                cancellationToken);
    }

    internal static Task<List<PurchaseRequisitionLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        CancellationToken cancellationToken) =>
        database.PurchaseRequisitionLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseRequisitionId == requisitionId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static PurchaseRequisitionView View(
        PurchaseRequisition requisition,
        IEnumerable<PurchaseRequisitionLine> lines) => new(
        requisition.Id,
        requisition.Version,
        requisition.DocumentNumber,
        requisition.LegalEntityId,
        requisition.DepartmentId,
        requisition.RequesterId,
        requisition.Status,
        requisition.RequiredDate,
        requisition.Source,
        requisition.PeggedDemandRef,
        ProcurementFormat.Money(requisition.EstimatedTotal, requisition.Currency),
        requisition.ApprovalInstanceId,
        requisition.RejectionReason,
        requisition.CreatedAt,
        requisition.UpdatedAt,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new PurchaseRequisitionLineView(
                line.Id,
                line.LineNumber,
                line.ItemId,
                ProcurementFormat.Quantity(line.Quantity, line.Uom),
                ProcurementFormat.Money(line.EstimatedUnitPrice, line.Currency),
                line.NeedDate,
                line.PeggedDemandRef))
            .ToList());

    internal static async Task<PurchaseRequisitionView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        CancellationToken cancellationToken)
    {
        var requisition = await FindAsync(database, tenantId, requisitionId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase requisition matches the identifier.");

        var lines = await LinesAsync(database, tenantId, requisitionId, cancellationToken);
        return View(requisition, lines);
    }
}

internal static class PurchaseRequisitionsEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CreatePurchaseRequisitionRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.RequisitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (body.DepartmentId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A requesting department is required.",
                new Dictionary<string, string> { ["departmentId"] = "Required." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        var requiredDate = ProcurementFormat.EnsureDate(body.RequiredDate, "requiredDate");
        var headerPeggedDemand = ProcurementFormat.Text(body.PeggedDemandRef, "peggedDemandRef", 128, false);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A purchase requisition requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var converter = services.GetService<IUomConverter>();
        var prepared = new List<PurchaseRequisitionLine>(body.Lines.Count);
        var lineNumber = 1;

        foreach (var line in body.Lines)
        {
            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var (_, _, baseQuantity) = await ProcurementItems.EnsurePurchasableAsync(
                items,
                converter,
                line.ItemId,
                body.LegalEntityId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            var price = line.EstimatedUnitPrice is null
                ? (Amount: 0m, Currency: entity.BaseCurrency)
                : ProcurementFormat.ParseMoney(line.EstimatedUnitPrice, "lines.estimatedUnitPrice");

            ProcurementFormat.EnsureCurrency(price.Amount, price.Currency, entity.BaseCurrency, "lines.estimatedUnitPrice.currency");

            prepared.Add(new PurchaseRequisitionLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PurchaseRequisitionId = Guid.Empty,
                LineNumber = lineNumber++,
                ItemId = line.ItemId,
                Quantity = baseQuantity.Value,
                Uom = baseQuantity.Uom,
                EstimatedUnitPrice = price.Amount,
                Currency = price.Currency,
                NeedDate = line.NeedDate ?? requiredDate,
                PeggedDemandRef = ProcurementFormat.Text(line.PeggedDemandRef, "lines.peggedDemandRef", 128, false),
            });
        }

        var total = ProcurementFormat.RoundMoney(prepared.Sum(x => x.Quantity * x.EstimatedUnitPrice));
        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Procurement", "purchase_requisition", body.LegalEntityId),
            cancellationToken);

        var requisitionId = Guid.NewGuid();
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
            RequiredDate = requiredDate,
            Source = ProcurementSources.Manual,
            PeggedDemandRef = headerPeggedDemand.Length == 0 ? null : headerPeggedDemand,
            EstimatedTotal = total,
            Currency = entity.BaseCurrency,
            ApprovalInstanceId = null,
            RejectionReason = null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var lines = prepared
            .Select(line => line with { PurchaseRequisitionId = requisitionId })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.PurchaseRequisitions.Add(requisition);
        database.PurchaseRequisitionLines.AddRange(lines);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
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

        context.Response.Headers.ETag = $"\"{requisition.Version}\"";
        return Results.Created(
            $"/api/v1/purchase-requisitions/{requisition.Id}",
            PurchaseRequisitionQueries.View(requisition, lines));
    }

    internal static async Task<IResult> Approve(
        Guid purchaseRequisitionId,
        PurchaseRequisitionDecisionRequest body,
        ProcurementDbContext database,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.RequisitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor);

        var decision = (body.Decision ?? "").Trim().ToLowerInvariant();

        if (decision is not ("approved" or "rejected"))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The decision must be approved or rejected.",
                new Dictionary<string, string> { ["decision"] = "approved or rejected." });
        }

        var reason = ProcurementFormat.Text(body.Reason, "reason", 500, false);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var requisition = await PurchaseRequisitionQueries.LockAsync(
            database,
            tenantId,
            purchaseRequisitionId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase requisition matches the identifier.");

        ProcurementRequest.RequireVersion(request, requisition.Version);

        if (!string.Equals(requisition.Status, PurchaseRequisitionStatuses.Submitted, StringComparison.Ordinal))
        {
            throw new Rejection(
                "PROCUREMENT_REQUISITION_TRANSITION_INVALID",
                $"A purchase requisition in {requisition.Status} cannot be decided.");
        }

        if (requisition.RequesterId == session.UserId)
        {
            throw new Rejection(
                "WORKFLOW_SELF_APPROVAL_FORBIDDEN",
                "The requester cannot approve the own purchase requisition.");
        }

        var approvalInstanceId = decision == "approved" ? Guid.NewGuid() : (Guid?)null;
        var updated = requisition with
        {
            Version = requisition.Version + 1,
            Status = decision == "approved"
                ? PurchaseRequisitionStatuses.Approved
                : PurchaseRequisitionStatuses.Draft,
            ApprovalInstanceId = approvalInstanceId,
            RejectionReason = decision == "rejected" && reason.Length > 0 ? reason : null,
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
            ApprovalInstanceId = approvalInstanceId,
            CreatedAt = now,
        });

        var eventId = Guid.NewGuid();

        if (decision == "approved")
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

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                decision,
                "PurchaseRequisition",
                requisition.Id,
                requisition.LegalEntityId,
                new { status = requisition.Status, requisition.ApprovalInstanceId },
                new { status = updated.Status, updated.ApprovalInstanceId, reason }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(await PurchaseRequisitionQueries.ViewAsync(database, tenantId, requisition.Id, cancellationToken));
    }

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = ProcurementRequest.Limit(request);
        var cursor = ProcurementRequest.Cursor(request);

        var query = database.PurchaseRequisitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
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

        var (rows, hasMore) = await ProcurementPaging.PageAsync(
            query.OrderBy(x => x.Id),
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
            hasMore && rows.Count > 0 ? ProcurementRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<PurchaseRequisitionView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid purchaseRequisitionId,
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);

        var requisition = await PurchaseRequisitionQueries.FindAsync(
            database,
            session.RequiredTenantId,
            purchaseRequisitionId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase requisition matches the identifier.");

        var lines = await PurchaseRequisitionQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            purchaseRequisitionId,
            cancellationToken);

        context.Response.Headers.ETag = $"\"{requisition.Version}\"";
        return Results.Ok(PurchaseRequisitionQueries.View(requisition, lines));
    }
}
