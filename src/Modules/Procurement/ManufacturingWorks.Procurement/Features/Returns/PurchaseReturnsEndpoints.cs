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
            var existing = await PurchaseReturnQueries.FindAsync(database, tenantId, replay.ResourceId, cancellationToken);

            if (existing is not null && existing.Status == PurchaseReturnStatuses.Draft)
            {
                return Results.Ok(await CompleteCoreAsync(database, scopeAuthorizer, stockMovements, purchaseReturnCrediting, auditTrail, tenantId, session.UserId, correlationId, existing.Id, cancellationToken));
            }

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

        await items.GetCompanySettings(tenantId, orderLine.ItemId, order.LegalEntityId, cancellationToken);
        var item = await items.Get(tenantId, orderLine.ItemId, cancellationToken);
        var converter = uomConverter;

        var baseQuantity = await ProcurementItems.BaseQuantityAsync(
            converter,
            tenantId,
            item,
            quantity.Value,
            quantity.Uom,
            cancellationToken);
        var returnQuantity = await ProcurementItems.FromBaseAsync(
            converter,
            tenantId,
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

        var purchaseReturnId = Guid.NewGuid();

        var purchaseReturn = new PurchaseReturn
        {
            Id = purchaseReturnId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = order.LegalEntityId,
            PurchaseOrderId = order.Id,
            Status = PurchaseReturnStatuses.Draft,
            StockPostingId = null,
            AccountingReference = null,
            CreatedBy = session.UserId,
            CreatedAt = now,
            PostedAt = null,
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
            WarehouseId = body.WarehouseId,
            StorageLocationId = body.StorageLocationId,
            LotId = body.LotId,
            SerialIds = body.SerialIds?.ToArray() ?? [],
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

            var existingReturn = await PurchaseReturnQueries.FindAsync(database, tenantId, existing.ResourceId, cancellationToken);

            if (existingReturn is { Status: PurchaseReturnStatuses.Draft })
            {
                return Results.Ok(await CompleteCoreAsync(database, scopeAuthorizer, stockMovements, purchaseReturnCrediting, auditTrail, tenantId, session.UserId, correlationId, existingReturn.Id, cancellationToken));
            }

            return Results.Ok(await PurchaseReturnQueries.ViewAsync(database, tenantId, existing.ResourceId, cancellationToken));
        }

        var completed = await CompleteCoreAsync(database, scopeAuthorizer, stockMovements, purchaseReturnCrediting, auditTrail, tenantId, session.UserId, correlationId, purchaseReturn.Id, cancellationToken);

        context.SetVersionHeader(completed.Version);
        return Results.Created($"/api/v1/purchase-returns/{purchaseReturn.Id}", completed);
    }

    internal static async Task<IResult> Complete(
        Guid purchaseReturnId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IPurchaseReturnCrediting purchaseReturnCrediting,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        return Results.Ok(await CompleteCoreAsync(database, scopeAuthorizer, stockMovements, purchaseReturnCrediting, auditTrail, session.RequiredTenantId, session.UserId, correlationId, purchaseReturnId, cancellationToken));
    }

    private static async Task<PurchaseReturnView> CompleteCoreAsync(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IPurchaseReturnCrediting purchaseReturnCrediting,
        IAuditTrail auditTrail,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        Guid purchaseReturnId,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var header = await database.PurchaseReturns
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == purchaseReturnId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase return matches the identifier.");
        var trackedHeader = header;
        var line = await database.PurchaseReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseReturnId == header.Id)
            .OrderBy(x => x.LineNumber)
            .FirstAsync(cancellationToken);

        if (header.Status == PurchaseReturnStatuses.Completed)
        {
            return PurchaseReturnQueries.View(header, line);
        }

        await scopeAuthorizer.DemandWarehouse(ProcurementPermissions.ReturnManage, line.WarehouseId, cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, header.PurchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");
        var orderLine = await database.PurchaseOrderLines
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.PurchaseOrderId == order.Id && x.Id == line.PurchaseOrderLineId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The purchase order line does not belong to this purchase order.");

        var alreadyReturned = await (
                from otherLine in database.PurchaseReturnLines
                join other in database.PurchaseReturns on otherLine.PurchaseReturnId equals other.Id
                where otherLine.TenantId == tenantId
                    && otherLine.PurchaseOrderLineId == orderLine.Id
                    && other.TenantId == tenantId
                    && other.Id != header.Id
                    && other.Status == PurchaseReturnStatuses.Completed
                select otherLine.Quantity)
            .SumAsync(cancellationToken);

        var returnable = Amounts.RoundQuantity(orderLine.ReceivedQuantity - alreadyReturned);

        if (line.Quantity > returnable)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RETURN_EXCEEDS_RECEIVED,
                "The return quantity exceeds the received quantity minus the quantity already returned.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderLineId"] = orderLine.Id.ToString(),
                    ["returnable"] = returnable.ToString("0.000000"),
                    ["requested"] = line.Quantity.ToString("0.000000"),
                });
        }

        Guid stockPostingId;

        if (header.StockPostingId is { } recordedPostingId)
        {
            stockPostingId = recordedPostingId;
        }
        else
        {
            var movementLines = new List<StockMovementLine>(Math.Max(1, line.SerialIds.Length));

            if (line.SerialIds.Length > 0)
            {
                foreach (var serialId in line.SerialIds)
                {
                    movementLines.Add(new StockMovementLine(
                        orderLine.ItemId,
                        1m,
                        orderLine.Uom,
                        line.WarehouseId,
                        line.StorageLocationId,
                        orderLine.UnitPrice,
                        line.LotId,
                        serialId));
                }
            }
            else
            {
                movementLines.Add(new StockMovementLine(
                    orderLine.ItemId,
                    line.Quantity,
                    orderLine.Uom,
                    line.WarehouseId,
                    line.StorageLocationId,
                    orderLine.UnitPrice,
                    line.LotId));
            }

            var movement = await stockMovements.PostPurchaseReturnIssue(
                new StockMovementRequest(
                    $"purchase-return:{header.Id}",
                    order.LegalEntityId,
                    new DocumentReference("Procurement", "purchase_return", header.Id),
                    movementLines),
                cancellationToken);
            stockPostingId = movement.PostingId;

            var withPosting = trackedHeader with { StockPostingId = stockPostingId, Version = trackedHeader.Version + 1 };
            database.Entry(trackedHeader).CurrentValues.SetValues(withPosting);
            await database.SaveChangesAsync(cancellationToken);
            header = withPosting;
        }

        var credit = await purchaseReturnCrediting.CreditReturn(
            new PurchaseReturnCreditRequest(
                $"purchase-return-credit:{header.Id}",
                tenantId,
                actorUserId,
                order.LegalEntityId,
                order.SupplierId,
                order.Id,
                header.Id,
                orderLine.ItemId,
                line.Quantity,
                orderLine.Uom,
                orderLine.UnitPrice,
                orderLine.TaxCode,
                order.Currency,
                DateOnly.FromDateTime(now.UtcDateTime),
                line.ReasonCode,
                correlationId),
            cancellationToken);

        var completed = trackedHeader with
        {
            Status = PurchaseReturnStatuses.Completed,
            AccountingReference = credit.DocumentNumber,
            PostedAt = now,
            Version = trackedHeader.Version + 1,
        };
        database.Entry(trackedHeader).CurrentValues.SetValues(completed);
        await database.SaveChangesAsync(cancellationToken);
        header = completed;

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
                    returnId = header.Id,
                    header.DocumentNumber,
                    purchaseOrderId = order.Id,
                    purchaseOrderLineId = orderLine.Id,
                    orderLine.ItemId,
                    quantity = line.Quantity,
                    uom = orderLine.Uom,
                    line.ReasonCode,
                    warehouseId = line.WarehouseId,
                    storageLocationId = line.StorageLocationId,
                    stockPostingId,
                    accountingReference = credit.DocumentNumber,
                },
                now,
                correlationId));
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "PurchaseReturn",
                header.Id,
                header.LegalEntityId,
                null,
                new
                {
                    header.DocumentNumber,
                    purchaseOrderId = order.Id,
                    purchaseOrderLineId = orderLine.Id,
                    quantity = line.Quantity,
                    line.ReasonCode,
                    warehouseId = line.WarehouseId,
                    stockPostingId,
                    accountingReference = credit.DocumentNumber,
                }),
            cancellationToken);

        return PurchaseReturnQueries.View(header, line);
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
