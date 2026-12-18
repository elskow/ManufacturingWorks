using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseReturnsEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IStockMovementPostings stockMovements,
        IPurchaseReturnCrediting purchaseReturnCrediting,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CreatePurchaseReturnRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        var quantity = ProcurementFormat.ParseQuantity(body.Quantity, "quantity");
        var reasonCode = Format.Text(body.ReasonCode, "reasonCode", 48, true);

        if (body.PurchaseOrderId == Guid.Empty || body.PurchaseOrderLineId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase order and a purchase order line are required.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderId"] = "Required.",
                    ["purchaseOrderLineId"] = "Required.",
                });
        }

        if (body.WarehouseId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A warehouse is required.",
                new Dictionary<string, string> { ["warehouseId"] = "Required." });
        }

        if (body.StorageLocationId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A source storage location is required.",
                new Dictionary<string, string> { ["storageLocationId"] = "Required." });
        }

        await scopeAuthorizer.DemandWarehouse(ProcurementPermissions.ReturnManage, body.WarehouseId, cancellationToken);

        var idempotencyKey = request.IdempotencyKey();

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "purchase_return" && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            return Results.Ok(await PurchaseReturnQueries.ViewAsync(database, tenantId, replay.ResourceId, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, body.PurchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        var orderLine = await database.PurchaseOrderLines
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.PurchaseOrderId == order.Id
                    && x.Id == body.PurchaseOrderLineId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "The purchase order line does not belong to this purchase order.",
                new Dictionary<string, string> { ["purchaseOrderLineId"] = body.PurchaseOrderLineId.ToString() });

        await items.GetCompanySettings(orderLine.ItemId, order.LegalEntityId, cancellationToken);
        var item = await items.Get(orderLine.ItemId, cancellationToken);
        var converter = uomConverter;

        var baseQuantity = await ProcurementItems.BaseQuantityAsync(
            converter,
            item,
            quantity.Value,
            quantity.Uom,
            cancellationToken);
        var returnQuantity = await ProcurementItems.FromBaseAsync(
            converter,
            item,
            baseQuantity,
            orderLine.Uom,
            cancellationToken);

        if (returnQuantity <= 0m)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                "The return quantity converts to a positive purchase order line quantity.",
                new Dictionary<string, string>
                {
                    ["quantity"] = returnQuantity.ToString("0.000000"),
                    ["uom"] = orderLine.Uom,
                });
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

        var returnable = Amounts.RoundQuantity(orderLine.ReceivedQuantity - alreadyReturned);

        if (returnQuantity > returnable)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RETURN_EXCEEDS_RECEIVED,
                "The return quantity exceeds the received quantity minus the quantity already returned.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderLineId"] = orderLine.Id.ToString(),
                    ["returnable"] = returnable.ToString("0.000000"),
                    ["requested"] = returnQuantity.ToString("0.000000"),
                });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Procurement", "purchase_return", order.LegalEntityId),
            cancellationToken);

        if (body.SerialIds is { Count: > 0 } && returnQuantity != body.SerialIds.Count)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RETURN_SERIAL_COUNT,
                "A serial-tracked return requires one serial number per returned unit.",
                new Dictionary<string, string>
                {
                    ["serialIds"] = $"Expected {returnQuantity:0} serial numbers.",
                });
        }

        var movementLines = new List<StockMovementLine>(body.SerialIds?.Count ?? 1);

        if (body.SerialIds is { Count: > 0 })
        {
            foreach (var serialId in body.SerialIds)
            {
                movementLines.Add(new StockMovementLine(
                    orderLine.ItemId,
                    1m,
                    orderLine.Uom,
                    body.WarehouseId,
                    body.StorageLocationId,
                    orderLine.UnitPrice,
                    body.LotId,
                    serialId));
            }
        }
        else
        {
            movementLines.Add(new StockMovementLine(
                orderLine.ItemId,
                returnQuantity,
                orderLine.Uom,
                body.WarehouseId,
                body.StorageLocationId,
                orderLine.UnitPrice,
                body.LotId));
        }

        var purchaseReturnId = Guid.NewGuid();

        var movement = await stockMovements.PostPurchaseReturnIssue(
            new StockMovementRequest(
                $"purchase-return:{idempotencyKey}",
                order.LegalEntityId,
                new DocumentReference("Procurement", "purchase_return", purchaseReturnId),
                movementLines),
            cancellationToken);

        var credit = await purchaseReturnCrediting.CreditReturn(
            new PurchaseReturnCreditRequest(
                $"purchase-return-credit:{idempotencyKey}",
                tenantId,
                session.UserId,
                order.LegalEntityId,
                order.SupplierId,
                order.Id,
                purchaseReturnId,
                orderLine.ItemId,
                returnQuantity,
                orderLine.Uom,
                orderLine.UnitPrice,
                orderLine.TaxCode,
                order.Currency,
                DateOnly.FromDateTime(now.UtcDateTime),
                reasonCode,
                correlationId),
            cancellationToken);

        var purchaseReturn = new PurchaseReturn
        {
            Id = purchaseReturnId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = order.LegalEntityId,
            PurchaseOrderId = order.Id,
            Status = PurchaseReturnStatuses.Completed,
            StockPostingId = movement.PostingId,
            AccountingReference = credit.DocumentNumber,
            CreatedBy = session.UserId,
            CreatedAt = now,
            PostedAt = now,
        };

        var purchaseReturnLine = new PurchaseReturnLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PurchaseReturnId = purchaseReturn.Id,
            LineNumber = 1,
            PurchaseOrderLineId = orderLine.Id,
            ItemId = orderLine.ItemId,
            Quantity = returnQuantity,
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
                    quantity = returnQuantity,
                    uom = orderLine.Uom,
                    reasonCode,
                    warehouseId = body.WarehouseId,
                    storageLocationId = body.StorageLocationId,
                    stockPostingId = movement.PostingId,
                    accountingReference = credit.DocumentNumber,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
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

        await auditTrail.Append(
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
                    quantity = returnQuantity,
                    reasonCode,
                    warehouseId = body.WarehouseId,
                    stockPostingId = movement.PostingId,
                    accountingReference = credit.DocumentNumber,
                }),
            cancellationToken);

        context.SetVersionHeader(purchaseReturn.Version);
        return Results.Created(
            $"/api/v1/purchase-returns/{purchaseReturn.Id}",
            PurchaseReturnQueries.View(purchaseReturn, purchaseReturnLine));
    }

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? purchaseOrderId,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.PurchaseReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (purchaseOrderId is { } orderId)
        {
            query = query.Where(x => x.PurchaseOrderId == orderId);
        }

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(ProcurementPermissions.Read, entityId, cancellationToken);
            query = query.Where(x => x.LegalEntityId == entityId);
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
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<PurchaseReturnView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid purchaseReturnId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        var purchaseReturn = await PurchaseReturnQueries.FindAsync(
            database,
            session.RequiredTenantId,
            purchaseReturnId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase return matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, purchaseReturn.LegalEntityId, cancellationToken);

        var lines = await PurchaseReturnQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            purchaseReturnId,
            cancellationToken);

        context.SetVersionHeader(purchaseReturn.Version);
        return Results.Ok(PurchaseReturnQueries.View(purchaseReturn, lines.First()));
    }
}
