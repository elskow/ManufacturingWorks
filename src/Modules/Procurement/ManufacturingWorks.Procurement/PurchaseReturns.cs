using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseReturnQueries
{
    internal static Task<PurchaseReturn?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseReturnId,
        CancellationToken cancellationToken) =>
        database.PurchaseReturns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == purchaseReturnId,
                cancellationToken);

    internal static Task<List<PurchaseReturnLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseReturnId,
        CancellationToken cancellationToken) =>
        database.PurchaseReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseReturnId == purchaseReturnId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static PurchaseReturnView View(PurchaseReturn purchaseReturn, PurchaseReturnLine line) => new(
        purchaseReturn.Id,
        purchaseReturn.Version,
        purchaseReturn.DocumentNumber,
        purchaseReturn.LegalEntityId,
        purchaseReturn.PurchaseOrderId,
        line.PurchaseOrderLineId,
        purchaseReturn.Status,
        ProcurementFormat.Quantity(line.Quantity, line.Uom),
        line.ReasonCode,
        line.StorageLocationId,
        purchaseReturn.CreatedBy,
        purchaseReturn.CreatedAt);

    internal static async Task<PurchaseReturnView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseReturnId,
        CancellationToken cancellationToken)
    {
        var purchaseReturn = await FindAsync(database, tenantId, purchaseReturnId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase return matches the identifier.");

        var lines = await LinesAsync(database, tenantId, purchaseReturnId, cancellationToken);
        return View(purchaseReturn, lines.First());
    }
}

internal static class PurchaseReturnsEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IItemCatalog items,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CreatePurchaseReturnRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.ReturnManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor);

        var idempotencyKey = ProcurementRequest.IdempotencyKey(request);

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "purchase_return" && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            return Results.Ok(await PurchaseReturnQueries.ViewAsync(database, tenantId, replay.ResourceId, cancellationToken));
        }

        var quantity = ProcurementFormat.ParseQuantity(body.Quantity, "quantity");
        var reasonCode = ProcurementFormat.Text(body.ReasonCode, "reasonCode", 48, true);

        if (body.PurchaseOrderId == Guid.Empty || body.PurchaseOrderLineId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A purchase order and a purchase order line are required.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderId"] = "Required.",
                    ["purchaseOrderLineId"] = "Required.",
                });
        }

        if (body.StorageLocationId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A source storage location is required.",
                new Dictionary<string, string> { ["storageLocationId"] = "Required." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, body.PurchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        var orderLine = await database.PurchaseOrderLines
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.PurchaseOrderId == order.Id
                    && x.Id == body.PurchaseOrderLineId,
                cancellationToken)
            ?? throw new Rejection(
                "PLATFORM_RESOURCE_NOT_FOUND",
                "The purchase order line does not belong to this purchase order.",
                new Dictionary<string, string> { ["purchaseOrderLineId"] = body.PurchaseOrderLineId.ToString() });

        await items.GetCompanySettings(orderLine.ItemId, order.LegalEntityId, cancellationToken);
        var item = await items.Get(orderLine.ItemId, cancellationToken);
        var converter = services.GetService<IUomConverter>();

        var baseQuantity = await ProcurementItems.BaseQuantityAsync(
            converter,
            item,
            quantity.Value,
            quantity.Uom,
            cancellationToken);

        if (!string.Equals(item.BaseUom, orderLine.Uom, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                "PROCUREMENT_UOM_MISMATCH",
                $"The return is expressed in {item.BaseUom} but the purchase order line is in {orderLine.Uom}.",
                new Dictionary<string, string> { ["uom"] = orderLine.Uom });
        }

        var alreadyReturned = await (
                from line in database.PurchaseReturnLines
                join header in database.PurchaseReturns on line.PurchaseReturnId equals header.Id
                where line.TenantId == tenantId
                    && line.PurchaseOrderLineId == orderLine.Id
                    && header.TenantId == tenantId
                    && header.Status == PurchaseReturnStatuses.Completed
                select line.Quantity)
            .SumAsync(cancellationToken);

        var returnable = ProcurementFormat.RoundQuantity(orderLine.ReceivedQuantity - alreadyReturned);

        if (baseQuantity > returnable)
        {
            throw new Rejection(
                "PROCUREMENT_RETURN_EXCEEDS_RECEIVED",
                "The return quantity exceeds the received quantity minus the quantity already returned.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderLineId"] = orderLine.Id.ToString(),
                    ["returnable"] = returnable.ToString("0.000000"),
                    ["requested"] = baseQuantity.ToString("0.000000"),
                });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Procurement", "purchase_return", order.LegalEntityId),
            cancellationToken);

        var purchaseReturn = new PurchaseReturn
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = order.LegalEntityId,
            PurchaseOrderId = order.Id,
            Status = PurchaseReturnStatuses.Completed,
            CreatedBy = session.UserId,
            CreatedAt = now,
        };

        var purchaseReturnLine = new PurchaseReturnLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PurchaseReturnId = purchaseReturn.Id,
            LineNumber = 1,
            PurchaseOrderLineId = orderLine.Id,
            ItemId = orderLine.ItemId,
            Quantity = baseQuantity,
            Uom = orderLine.Uom,
            ReasonCode = reasonCode,
            StorageLocationId = body.StorageLocationId,
        };

        database.PurchaseReturns.Add(purchaseReturn);
        database.PurchaseReturnLines.Add(purchaseReturnLine);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "purchase_return",
            Key = idempotencyKey,
            ResourceId = purchaseReturn.Id,
            CreatedAt = now,
        });

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PurchaseReturnPosted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    returnId = purchaseReturn.Id,
                    purchaseReturn.DocumentNumber,
                    purchaseOrderId = order.Id,
                    purchaseOrderLineId = orderLine.Id,
                    orderLine.ItemId,
                    quantity = baseQuantity,
                    uom = orderLine.Uom,
                    reasonCode,
                    storageLocationId = body.StorageLocationId,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (ProcurementErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var existing = await database.IdempotencyKeys
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Operation == "purchase_return" && x.Key == idempotencyKey,
                    cancellationToken);

            if (existing is null)
            {
                throw;
            }

            return Results.Ok(await PurchaseReturnQueries.ViewAsync(database, tenantId, existing.ResourceId, cancellationToken));
        }

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "posted",
                "PurchaseReturn",
                purchaseReturn.Id,
                purchaseReturn.LegalEntityId,
                null,
                new
                {
                    purchaseReturn.DocumentNumber,
                    purchaseOrderId = order.Id,
                    purchaseOrderLineId = orderLine.Id,
                    quantity = baseQuantity,
                    reasonCode,
                }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{purchaseReturn.Version}\"";
        return Results.Created(
            $"/api/v1/purchase-returns/{purchaseReturn.Id}",
            PurchaseReturnQueries.View(purchaseReturn, purchaseReturnLine));
    }

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? purchaseOrderId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = ProcurementRequest.Limit(request);
        var cursor = ProcurementRequest.Cursor(request);

        var query = database.PurchaseReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (purchaseOrderId is { } orderId)
        {
            query = query.Where(x => x.PurchaseOrderId == orderId);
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
            : await database.PurchaseReturnLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.PurchaseReturnId))
                .ToListAsync(cancellationToken);

        var byReturn = lineRows
            .GroupBy(x => x.PurchaseReturnId)
            .ToDictionary(x => x.Key, x => x.OrderBy(line => line.LineNumber).First());

        var views = rows
            .Where(row => byReturn.ContainsKey(row.Id))
            .Select(row => PurchaseReturnQueries.View(row, byReturn[row.Id]))
            .ToList();

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? ProcurementRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<PurchaseReturnView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid purchaseReturnId,
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);

        var purchaseReturn = await PurchaseReturnQueries.FindAsync(
            database,
            session.RequiredTenantId,
            purchaseReturnId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase return matches the identifier.");

        var lines = await PurchaseReturnQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            purchaseReturnId,
            cancellationToken);

        context.Response.Headers.ETag = $"\"{purchaseReturn.Version}\"";
        return Results.Ok(PurchaseReturnQueries.View(purchaseReturn, lines.First()));
    }
}
