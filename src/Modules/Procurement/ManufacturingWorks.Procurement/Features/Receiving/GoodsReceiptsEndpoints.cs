using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal static class GoodsReceiptsEndpoints
{
    internal sealed record PreparedReceiptLine(
        Guid PurchaseOrderLineId,
        Guid ItemId,
        decimal Quantity,
        string Uom,
        decimal UnitCost,
        Guid? LotId,
        Guid[] SerialIds,
        Guid StorageLocationId);

    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IStockMovementPostings stockMovements,
        IAccountingPosting accounting,
        ITrackingDirectory tracking,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CreateGoodsReceiptRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.ReceiptPost);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var idempotencyKey = request.IdempotencyKey();

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "goods_receipt" && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            return Results.Ok(await GoodsReceiptQueries.ViewAsync(database, tenantId, replay.ResourceId, cancellationToken));
        }

        if (body.LegalEntityId == Guid.Empty || body.PurchaseOrderId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity and a purchase order are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["purchaseOrderId"] = "Required.",
                });
        }

        if (body.WarehouseId == Guid.Empty || body.StorageLocationId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A warehouse and a storage location are required.",
                new Dictionary<string, string>
                {
                    ["warehouseId"] = "Required.",
                    ["storageLocationId"] = "Required.",
                });
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A goods receipt requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        var receivedAt = (body.ReceivedAt ?? now).ToUniversalTime();
        var converter = uomConverter;
        var receiptId = ProcurementRequest.DeterministicId(tenantId, idempotencyKey);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await using var periodLock = await accounting.LockPeriod(
            tenantId,
            body.LegalEntityId,
            now,
            cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, body.PurchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        if (order.LegalEntityId != body.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_LEGAL_ENTITY_MISMATCH,
                "The purchase order belongs to another legal entity.",
                new Dictionary<string, string> { ["legalEntityId"] = order.LegalEntityId.ToString() });
        }

        if (order.Status is not (PurchaseOrderStatuses.Issued or PurchaseOrderStatuses.PartiallyReceived))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A purchase order in {order.Status} cannot receive.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var concurrentReplay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == "goods_receipt" && x.Key == idempotencyKey,
                cancellationToken);

        if (concurrentReplay is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Results.Ok(await GoodsReceiptQueries.ViewAsync(database, tenantId, concurrentReplay.ResourceId, cancellationToken));
        }

        var orderLines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var orderLineById = orderLines.ToDictionary(x => x.Id);

        var prepared = new List<PreparedReceiptLine>(body.Lines.Count);
        var requestedByOrderLine = new Dictionary<Guid, decimal>();

        foreach (var line in body.Lines)
        {
            if (!orderLineById.TryGetValue(line.PurchaseOrderLineId, out var orderLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = line.PurchaseOrderLineId.ToString() });
            }

            await items.GetCompanySettings(orderLine.ItemId, body.LegalEntityId, cancellationToken);
            var item = await items.Get(orderLine.ItemId, cancellationToken);

            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var baseQuantity = await ProcurementItems.BaseQuantityAsync(
                converter,
                item,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            if (!string.Equals(item.BaseUom, orderLine.Uom, StringComparison.OrdinalIgnoreCase))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_UOM_MISMATCH,
                    $"The receipt is expressed in {item.BaseUom} but the purchase order line is in {orderLine.Uom}.",
                    new Dictionary<string, string> { ["uom"] = orderLine.Uom });
            }

            var (unitCost, costCurrency) = line.UnitCost is null
                ? (orderLine.UnitPrice, order.Currency)
                : ProcurementFormat.ParseMoney(line.UnitCost, "lines.unitCost");

            ProcurementFormat.EnsureCurrency(unitCost, costCurrency, order.Currency, "lines.unitCost.currency");

            if (line.LotId is not null && !string.IsNullOrWhiteSpace(line.LotCode))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_TRACKING_AMBIGUOUS,
                    "A receipt line carries either a lot identifier or a lot code, not both.",
                    new Dictionary<string, string> { ["lotCode"] = "Use a lot code or a lot identifier." });
            }

            if (!string.IsNullOrWhiteSpace(line.LotCode) && !item.Tracking.LotTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                    $"The item {item.Code} is not lot-tracked.",
                    new Dictionary<string, string> { ["lotCode"] = "The item is not lot-tracked." });
            }

            if (!string.IsNullOrWhiteSpace(line.SerialCode) && !item.Tracking.SerialTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                    $"The item {item.Code} is not serial-tracked.",
                    new Dictionary<string, string> { ["serialCode"] = "The item is not serial-tracked." });
            }

            var lotId = line.LotId;

            if (!string.IsNullOrWhiteSpace(line.LotCode))
            {
                var lot = await tracking.ResolveLot(
                    orderLine.ItemId,
                    line.LotCode,
                    line.LotExpiresAt,
                    true,
                    cancellationToken);

                lotId = lot.Id;
            }

            var serialIds = (line.SerialIds ?? []).Distinct().ToArray();

            if (!string.IsNullOrWhiteSpace(line.SerialCode) && serialIds.Length > 0)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_TRACKING_AMBIGUOUS,
                    "A receipt line carries either serial identifiers or a serial code, not both.",
                    new Dictionary<string, string> { ["serialCode"] = "Use a serial code or serial identifiers." });
            }

            if (!string.IsNullOrWhiteSpace(line.SerialCode))
            {
                if (baseQuantity != 1m)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_SERIAL_QUANTITY_INVALID,
                        "A serial code receipt line carries a quantity of exactly one.",
                        new Dictionary<string, string> { ["quantity"] = baseQuantity.ToString("0.000000") });
                }

                var serial = await tracking.ResolveSerial(
                    orderLine.ItemId,
                    line.SerialCode,
                    lotId,
                    true,
                    cancellationToken);

                serialIds = [serial.Id];
            }

            if (serialIds.Length > 0 && baseQuantity != serialIds.Length)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_SERIAL_QUANTITY_INVALID,
                    "The receipt quantity must equal the number of serial numbers.",
                    new Dictionary<string, string> { ["serialIds"] = serialIds.Length.ToString() });
            }

            var storageLocationId = line.StorageLocationId ?? body.StorageLocationId;

            if (storageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A storage location is required on every line.",
                    new Dictionary<string, string> { ["storageLocationId"] = "Required." });
            }

            prepared.Add(new PreparedReceiptLine(
                orderLine.Id,
                orderLine.ItemId,
                baseQuantity,
                orderLine.Uom,
                unitCost,
                lotId,
                serialIds,
                storageLocationId));

            requestedByOrderLine[orderLine.Id] = Amounts.RoundQuantity(
                requestedByOrderLine.GetValueOrDefault(orderLine.Id) + baseQuantity);
        }

        foreach (var (orderLineId, requested) in requestedByOrderLine)
        {
            var orderLine = orderLineById[orderLineId];
            var remaining = PurchaseOrderQueries.Remaining(orderLine);

            if (requested > remaining)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_OVER_RECEIPT,
                    "The requested quantity exceeds the remaining quantity of the purchase order line.",
                    new Dictionary<string, string>
                    {
                        ["purchaseOrderLineId"] = orderLineId.ToString(),
                        ["remaining"] = remaining.ToString("0.000000"),
                        ["requested"] = requested.ToString("0.000000"),
                    });
            }
        }

        var movementLines = new List<StockMovementLine>(prepared.Count);

        foreach (var line in prepared)
        {
            if (line.SerialIds.Length == 0)
            {
                movementLines.Add(new StockMovementLine(
                    line.ItemId,
                    line.Quantity,
                    line.Uom,
                    body.WarehouseId,
                    line.StorageLocationId,
                    line.UnitCost,
                    line.LotId));
                continue;
            }

            foreach (var serialId in line.SerialIds)
            {
                movementLines.Add(new StockMovementLine(
                    line.ItemId,
                    1m,
                    line.Uom,
                    body.WarehouseId,
                    line.StorageLocationId,
                    line.UnitCost,
                    line.LotId,
                    serialId));
            }
        }

        var movement = await stockMovements.PostGoodsReceipt(
            new StockMovementRequest(
                $"goods-receipt:{receiptId}",
                body.LegalEntityId,
                new DocumentReference("Procurement", "goods_receipt", receiptId),
                movementLines),
            cancellationToken);

        var receipt = new GoodsReceipt
        {
            Id = receiptId,
            TenantId = tenantId,
            Number = movement.DocumentNumber,
            LegalEntityId = body.LegalEntityId,
            PurchaseOrderId = order.Id,
            WarehouseId = body.WarehouseId,
            StorageLocationId = body.StorageLocationId,
            ReceivedAt = receivedAt,
            ActorUserId = session.UserId,
            StockPostingId = movement.PostingId,
            CreatedAt = now,
        };

        var receiptLines = prepared
            .Select((line, index) => new GoodsReceiptLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                GoodsReceiptId = receiptId,
                LineNumber = index + 1,
                PurchaseOrderLineId = line.PurchaseOrderLineId,
                ItemId = line.ItemId,
                Quantity = line.Quantity,
                Uom = line.Uom,
                UnitCost = line.UnitCost,
                Currency = order.Currency,
                LotId = line.LotId,
                SerialIds = line.SerialIds,
                StorageLocationId = line.StorageLocationId,
            })
            .ToList();

        foreach (var line in receiptLines)
        {
            var orderLine = orderLineById[line.PurchaseOrderLineId];
            var updatedLine = orderLine with
            {
                ReceivedQuantity = Amounts.RoundQuantity(orderLine.ReceivedQuantity + line.Quantity),
            };

            database.Entry(orderLine).CurrentValues.SetValues(updatedLine);
            orderLineById[line.PurchaseOrderLineId] = updatedLine;
        }

        var fullyReceived = orderLineById.Values.All(x => PurchaseOrderQueries.Remaining(x) <= 0);
        var nextStatus = order.Status;

        if (fullyReceived)
        {
            nextStatus = PurchaseOrderStatuses.FullyReceived;
            PurchaseOrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }
        else if (order.Status == PurchaseOrderStatuses.Issued)
        {
            nextStatus = PurchaseOrderStatuses.PartiallyReceived;
            PurchaseOrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "GoodsReceiptPosted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    receiptId,
                    receipt.Number,
                    order.LegalEntityId,
                    purchaseOrderId = order.Id,
                    stockPostingId = movement.PostingId,
                    lines = receiptLines.Select(x => new
                    {
                        x.PurchaseOrderLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.UnitCost,
                        x.LotId,
                        x.SerialIds,
                        x.StorageLocationId,
                    }),
                },
                now,
                ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        database.GoodsReceipts.Add(receipt);
        database.GoodsReceiptLines.AddRange(receiptLines);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "goods_receipt",
            Key = idempotencyKey,
            ResourceId = receiptId,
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
                    x => x.TenantId == tenantId && x.Operation == "goods_receipt" && x.Key == idempotencyKey,
                    cancellationToken);

            if (existing is null)
            {
                throw;
            }

            return Results.Ok(await GoodsReceiptQueries.ViewAsync(database, tenantId, existing.ResourceId, cancellationToken));
        }

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "GoodsReceipt",
                receipt.Id,
                receipt.LegalEntityId,
                null,
                new
                {
                    receipt.Number,
                    receipt.PurchaseOrderId,
                    receipt.StockPostingId,
                    lineCount = receiptLines.Count,
                    quantity = receiptLines.Sum(x => x.Quantity),
                }),
            cancellationToken);

        context.SetVersionHeader(updatedOrder.Version);
        return Results.Created(
            $"/api/v1/goods-receipts/{receipt.Id}",
            GoodsReceiptQueries.View(receipt, receiptLines));
    }

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? purchaseOrderId,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.GoodsReceipts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (purchaseOrderId is { } orderId)
        {
            query = query.Where(x => x.PurchaseOrderId == orderId);
        }

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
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
            : await database.GoodsReceiptLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.GoodsReceiptId))
                .ToListAsync(cancellationToken);

        var byReceipt = lineRows.GroupBy(x => x.GoodsReceiptId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(receipt => GoodsReceiptQueries.View(
                receipt,
                byReceipt.GetValueOrDefault(receipt.Id, [])))
            .ToList();

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<GoodsReceiptView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid goodsReceiptId,
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);

        return Results.Ok(await GoodsReceiptQueries.ViewAsync(
            database,
            session.RequiredTenantId,
            goodsReceiptId,
            cancellationToken));
    }
}
