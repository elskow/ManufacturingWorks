using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal static partial class GoodsReceiptsEndpoints
{
    internal sealed record PreparedReceiptLine(
        Guid PurchaseOrderLineId,
        Guid ItemId,
        decimal Quantity,
        decimal RejectedQuantity,
        string Uom,
        decimal UnitCost,
        Guid? LotId,
        Guid[] SerialIds,
        Guid? StorageLocationId,
        decimal LandedCostAmount,
        string Ownership,
        Guid? OwnerPartyId);

    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IWarehouseDirectory warehouses,
        IExchangeRateReader fxRates,
        IStockMovementPostings stockMovements,
        IAccountingPosting accounting,
        ITrackingDirectory tracking,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CreateGoodsReceiptRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var (view, created) = await CreateCoreAsync(
            database,
            scopeAuthorizer,
            items,
            legalEntities,
            warehouses,
            fxRates,
            stockMovements,
            accounting,
            tracking,
            numbering,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            context,
            body,
            uomConverter,
            cancellationToken);

        return created
            ? Results.Created($"/api/v1/goods-receipts/{view.Id}", view)
            : Results.Ok(view);
    }

    internal static async Task<(GoodsReceiptView View, bool Created)> CreateCoreAsync(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IWarehouseDirectory warehouses,
        IExchangeRateReader fxRates,
        IStockMovementPostings stockMovements,
        IAccountingPosting accounting,
        ITrackingDirectory tracking,
        IDocumentNumbering numbering,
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
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty || body.PurchaseOrderId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity and a purchase order are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["purchaseOrderId"] = "Required."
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
                "A storage location identifier must not be empty.",
                new Dictionary<string, string> { ["storageLocationId"] = "Omit to use the warehouse default." });
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A goods receipt requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await scopeAuthorizer.DemandWarehouse(ProcurementPermissions.ReceiptPost, body.WarehouseId, cancellationToken);

        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = ProcurementRequest.RequestFingerprint(body);
        var replay = await ProcurementRequest.FindIdempotencyAsync(
            database,
            tenantId,
            "goods_receipt",
            idempotencyKey,
            fingerprint,
            cancellationToken);

        if (replay is not null)
        {
            return (await GoodsReceiptQueries.ViewAsync(database, tenantId, replay.ResourceId, cancellationToken), false);
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);
        await ProcurementScope.EnsureWarehouseAsync(warehouses, tenantId, body.LegalEntityId, body.WarehouseId, body.StorageLocationId, cancellationToken);

        var receivedAt = (body.ReceivedAt ?? now).ToUniversalTime();
        var receiptId = ProcurementRequest.DeterministicId(tenantId, idempotencyKey);

        await using var periodLock = await accounting.LockPeriod(
            tenantId,
            body.LegalEntityId,
            now,
            cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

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

        if (body.SupplierId is { } supplierId && supplierId != Guid.Empty && supplierId != order.SupplierId)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SUPPLIER_MISMATCH,
                "The receipt supplier does not match the purchase order supplier.",
                new Dictionary<string, string>
                {
                    ["supplierId"] = supplierId.ToString(),
                    ["purchaseOrderSupplierId"] = order.SupplierId.ToString()
                });
        }

        var concurrentReplay = await ProcurementRequest.FindIdempotencyAsync(
            database,
            tenantId,
            "goods_receipt",
            idempotencyKey,
            fingerprint,
            cancellationToken);

        if (concurrentReplay is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return (await GoodsReceiptQueries.ViewAsync(database, tenantId, concurrentReplay.ResourceId, cancellationToken), false);
        }

        var orderLines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var orderLineById = orderLines.ToDictionary(x => x.Id);

        var prepared = new List<PreparedReceiptLine>(body.Lines.Count);
        var acceptedByOrderLine = new Dictionary<Guid, decimal>();
        var seenSerialIds = new HashSet<Guid>();
        var lotReferences = await tracking.FindLots(
            body.Lines.Where(x => x.LotId is not null).Select(x => x.LotId!.Value).ToList(),
            cancellationToken);
        var serialReferences = (await tracking.FindSerials(
                body.Lines.SelectMany(x => x.SerialIds ?? []).ToList(),
                cancellationToken))
            .ToDictionary(x => x.Key, x => x.Value);

        foreach (var line in body.Lines)
        {
            if (!orderLineById.TryGetValue(line.PurchaseOrderLineId, out var orderLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = line.PurchaseOrderLineId.ToString() });
            }

            await items.GetCompanySettings(tenantId, orderLine.ItemId, body.LegalEntityId, cancellationToken);
            var item = await items.Get(tenantId, orderLine.ItemId, cancellationToken);

            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var baseQuantity = await ProcurementItems.BaseQuantityAsync(
                uomConverter,
                tenantId,
                item,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            var rejectedBase = 0m;
            if (line.RejectedQuantity is not null)
            {
                var rejectedQuantity = ProcurementFormat.ParseNonNegativeQuantity(
                    line.RejectedQuantity,
                    "lines.rejectedQuantity");
                rejectedBase = await ProcurementItems.BaseQuantityAsync(
                    uomConverter,
                    tenantId,
                    item,
                    rejectedQuantity.Value,
                    rejectedQuantity.Uom,
                    cancellationToken);
            }

            if (rejectedBase > baseQuantity)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                    "The rejected quantity must not exceed the received quantity.",
                    new Dictionary<string, string>
                    {
                        ["quantity"] = baseQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["rejectedQuantity"] = rejectedBase.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            var orderedQuantity = await ProcurementItems.FromBaseAsync(
                uomConverter,
                tenantId,
                item,
                baseQuantity,
                orderLine.Uom,
                cancellationToken);
            var rejectedOrdered = rejectedBase > 0m
                ? await ProcurementItems.FromBaseAsync(
                    uomConverter,
                    tenantId,
                    item,
                    rejectedBase,
                    orderLine.Uom,
                    cancellationToken)
                : 0m;

            if (orderedQuantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                    "The receipt quantity converts to a positive purchase order line quantity.",
                    new Dictionary<string, string>
                    {
                        ["quantity"] = orderedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["uom"] = orderLine.Uom
                    });
            }

            if (rejectedOrdered > orderedQuantity)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                    "The rejected quantity must not exceed the received quantity.",
                    new Dictionary<string, string>
                    {
                        ["quantity"] = orderedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["rejectedQuantity"] = rejectedOrdered.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            var acceptedOrdered = Amounts.RoundQuantity(orderedQuantity - rejectedOrdered);

            if (rejectedBase > 0 && item.Tracking.SerialTracked)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_SERIAL_QUANTITY_INVALID,
                    "A rejected quantity cannot be recorded on a serial-tracked receipt line.",
                    new Dictionary<string, string> { ["rejectedQuantity"] = rejectedBase.ToString("0.000000", CultureInfo.InvariantCulture) });
            }

            var (unitCost, costCurrency) = line.UnitCost is null
                ? (orderLine.UnitPrice, order.Currency)
                : ProcurementFormat.ParseMoney(line.UnitCost, "lines.unitCost");

            ProcurementFormat.EnsureCurrency(unitCost, costCurrency, order.Currency, "lines.unitCost.currency");

            var landedCostAmount = 0m;

            if (line.LandedCostAmount is not null)
            {
                var (landedAmount, landedCurrency) = ProcurementFormat.ParseMoney(line.LandedCostAmount, "lines.landedCostAmount");
                ProcurementFormat.EnsureCurrency(landedAmount, landedCurrency, order.Currency, "lines.landedCostAmount.currency");

                landedCostAmount = Amounts.RoundMoney(landedAmount);
            }

            var ownership = string.IsNullOrWhiteSpace(line.Ownership)
                ? "owned"
                : line.Ownership.Trim().ToLowerInvariant();
            Guid? ownerPartyId = null;

            if (ownership == "consignment")
            {
                ownerPartyId = line.OwnerPartyId is { } requestedOwner && requestedOwner != Guid.Empty
                    ? requestedOwner
                    : order.SupplierId;
            }
            else if (ownership != "owned")
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_OWNERSHIP_INVALID,
                    "A receipt line is either owned stock or consignment stock naming the owning party.",
                    new Dictionary<string, string> { ["lines.ownership"] = "owned, or consignment with an ownerPartyId." });
            }

            if (line.LotId is not null && !string.IsNullOrWhiteSpace(line.LotCode))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_TRACKING_AMBIGUOUS,
                    "A receipt line carries either a lot identifier or a lot code, not both.",
                    new Dictionary<string, string> { ["lotCode"] = "Use a lot code or a lot identifier." });
            }

            if (line.LotId is not null && !item.Tracking.LotTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                    $"The item {item.Code} is not lot-tracked.",
                    new Dictionary<string, string> { ["lotId"] = "The item is not lot-tracked." });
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

            if (line.LotId is { } explicitLotId)
            {
                if (!lotReferences.TryGetValue(explicitLotId, out var explicitLot))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_NOT_FOUND,
                        "No lot matches the identifier.",
                        new Dictionary<string, string> { ["lotId"] = explicitLotId.ToString() });
                }

                if (explicitLot.ItemId != orderLine.ItemId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_ITEM_MISMATCH,
                        "The lot belongs to another item.",
                        new Dictionary<string, string> { ["lotId"] = explicitLotId.ToString() });
                }
            }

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

            var suppliedSerialIds = line.SerialIds ?? [];

            if (suppliedSerialIds.Count != suppliedSerialIds.Distinct().Count())
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_DUPLICATE,
                    "A serial number appears more than once on the receipt.",
                    new Dictionary<string, string> { ["serialIds"] = "Duplicate serial number." });
            }

            var serialIds = suppliedSerialIds.Distinct().ToArray();

            if (!string.IsNullOrWhiteSpace(line.SerialCode) && serialIds.Length > 0)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_TRACKING_AMBIGUOUS,
                    "A receipt line carries either serial identifiers or a serial code, not both.",
                    new Dictionary<string, string> { ["serialCode"] = "Use a serial code or serial identifiers." });
            }

            if (!string.IsNullOrWhiteSpace(line.SerialCode))
            {
                if (acceptedOrdered != 1m)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_SERIAL_QUANTITY_INVALID,
                        "A serial code receipt line carries a quantity of exactly one.",
                        new Dictionary<string, string> { ["quantity"] = acceptedOrdered.ToString("0.000000", CultureInfo.InvariantCulture) });
                }

                var serial = await tracking.ResolveSerial(
                    orderLine.ItemId,
                    line.SerialCode,
                    lotId,
                    true,
                    cancellationToken);

                serialReferences[serial.Id] = serial;
                serialIds = [serial.Id];
            }

            foreach (var serialId in serialIds)
            {
                if (!serialReferences.TryGetValue(serialId, out var serialReference))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_NOT_FOUND,
                        "No serial number matches the identifier.",
                        new Dictionary<string, string> { ["serialIds"] = serialId.ToString() });
                }

                if (serialReference.ItemId != orderLine.ItemId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_ITEM_MISMATCH,
                        "A serial number belongs to another item.",
                        new Dictionary<string, string> { ["serialIds"] = serialId.ToString() });
                }

                if (lotId is { } expectedLotId
                    && serialReference.LotId is { } serialLotId
                    && serialLotId != expectedLotId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_LOT_MISMATCH,
                        "A serial number belongs to another lot.",
                        new Dictionary<string, string> { ["serialIds"] = serialId.ToString() });
                }

                if (!seenSerialIds.Add(serialId))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_DUPLICATE,
                        "A serial number appears more than once on the receipt.",
                        new Dictionary<string, string> { ["serialIds"] = serialId.ToString() });
                }
            }

            if (item.Tracking.SerialTracked)
            {
                if (serialIds.Length != acceptedOrdered)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_SERIAL_QUANTITY_INVALID,
                        "The receipt quantity must equal the number of serial numbers.",
                        new Dictionary<string, string>
                        {
                            ["quantity"] = acceptedOrdered.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["serialIds"] = serialIds.Length.ToString()
                        });
                }
            }
            else if (serialIds.Length > 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                    $"The item {item.Code} is not serial-tracked.",
                    new Dictionary<string, string> { ["serialIds"] = "The item is not serial-tracked." });
            }

            if (line.StorageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A storage location identifier must not be empty.",
                    new Dictionary<string, string> { ["lines.storageLocationId"] = "Omit to use the warehouse default." });
            }

            var storageLocationId = line.StorageLocationId ?? body.StorageLocationId;

            if (storageLocationId is { } resolvedStorageLocationId)
            {
                await ProcurementScope.EnsureLocationAsync(warehouses, body.WarehouseId, resolvedStorageLocationId, cancellationToken);
            }

            prepared.Add(new PreparedReceiptLine(
                orderLine.Id,
                orderLine.ItemId,
                orderedQuantity,
                rejectedOrdered,
                orderLine.Uom,
                unitCost,
                lotId,
                serialIds,
                storageLocationId,
                landedCostAmount,
                ownership,
                ownerPartyId));

            acceptedByOrderLine[orderLine.Id] = Amounts.RoundQuantity(
                acceptedByOrderLine.GetValueOrDefault(orderLine.Id) + acceptedOrdered);
        }

        var receiptSettings = await database.ProcurementSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == body.LegalEntityId,
                cancellationToken);
        var overReceiptTolerancePercent = receiptSettings?.OverReceiptTolerancePercent ?? 0m;
        var pendingByOrderLine = await PendingOpenAcceptedAsync(
            database,
            tenantId,
            acceptedByOrderLine.Keys.ToList(),
            cancellationToken);

        foreach (var (orderLineId, accepted) in acceptedByOrderLine)
        {
            var orderLine = orderLineById[orderLineId];
            var remaining = PurchaseOrderQueries.Remaining(orderLine);
            var pending = pendingByOrderLine.GetValueOrDefault(orderLineId);
            var tolerance = ProcurementTolerances.OverReceiptAllowance(
                orderLine.OrderedQuantity,
                overReceiptTolerancePercent);
            var available = Amounts.RoundQuantity(remaining + tolerance - pending);

            if (accepted > available)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_OVER_RECEIPT,
                    "The accepted quantity exceeds the remaining quantity plus the legal-entity over-receipt tolerance of the purchase order line.",
                    new Dictionary<string, string>
                    {
                        ["purchaseOrderLineId"] = orderLineId.ToString(),
                        ["remaining"] = available.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = accepted.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["overReceiptTolerancePercent"] = overReceiptTolerancePercent.ToString("0.0000", CultureInfo.InvariantCulture)
                    });
            }
        }

        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Inventory", "goods_receipt", body.LegalEntityId),
            cancellationToken)).Value;

        var receipt = new GoodsReceipt
        {
            Id = receiptId,
            TenantId = tenantId,
            Number = number,
            LegalEntityId = body.LegalEntityId,
            PurchaseOrderId = order.Id,
            WarehouseId = body.WarehouseId,
            StorageLocationId = body.StorageLocationId,
            ReceivedAt = receivedAt,
            ActorUserId = session.UserId,
            StockPostingId = null,
            Status = GoodsReceiptStatuses.Open,
            PostedAt = null,
            CreatedAt = now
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
                RejectedQuantity = line.RejectedQuantity,
                Uom = line.Uom,
                UnitCost = line.UnitCost,
                Currency = order.Currency,
                LotId = line.LotId,
                SerialIds = line.SerialIds,
                StorageLocationId = line.StorageLocationId,
                LandedCostAmount = line.LandedCostAmount,
                Ownership = line.Ownership,
                OwnerPartyId = line.OwnerPartyId
            })
            .ToList();

        database.GoodsReceipts.Add(receipt);
        database.GoodsReceiptLines.AddRange(receiptLines);

        var requestCorrelationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        foreach (var receiptLine in receiptLines)
        {
            var requestedEventId = Guid.NewGuid();

            OutboxWriter<OutboxMessage>.Add(
                database,
                OutboxWriter<OutboxMessage>.Create(
                    tenantId,
                    requestedEventId,
                    "GoodsReceiptRequested",
                    new
                    {
                        eventId = requestedEventId,
                        tenantId,
                        occurredAt = now,
                        requestId = receiptId,
                        receiptLine.PurchaseOrderLineId,
                        requestedQty = receiptLine.Quantity,
                        warehouseId = receipt.WarehouseId,
                        receiptLine.StorageLocationId,
                        requestedBy = session.UserId
                    },
                    now,
                    requestCorrelationId));
        }
        ProcurementRequest.AddIdempotencyKey(
            database,
            tenantId,
            "goods_receipt",
            idempotencyKey,
            fingerprint,
            receiptId,
            now);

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

            ProcurementRequest.EnsureIdempotencyFingerprint(existing, fingerprint);
            return (await GoodsReceiptQueries.ViewAsync(database, tenantId, existing.ResourceId, cancellationToken), false);
        }

        var view = await PostReceiptAsync(
            database,
            stockMovements,
            items,
            tracking,
            legalEntities,
            warehouses,
            fxRates,
            auditTrail,
            httpContextAccessor,
            tenantId,
            receiptId,
            cancellationToken);

        return (view, true);
    }

    internal static async Task<IResult> Post(
        Guid goodsReceiptId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IItemCatalog items,
        ITrackingDirectory tracking,
        ILegalEntityDirectory legalEntities,
        IWarehouseDirectory warehouses,
        IExchangeRateReader fxRates,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        request.IdempotencyKey();

        var receipt = await GoodsReceiptQueries.FindAsync(database, tenantId, goodsReceiptId, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No goods receipt matches the identifier.");

        await scopeAuthorizer.DemandWarehouse(
            ProcurementPermissions.ReceiptPost,
            receipt.WarehouseId,
            cancellationToken);

        var view = await PostReceiptAsync(
            database,
            stockMovements,
            items,
            tracking,
            legalEntities,
            warehouses,
            fxRates,
            auditTrail,
            httpContextAccessor,
            tenantId,
            goodsReceiptId,
            cancellationToken);

        return Results.Ok(view);
    }

    private static async Task<GoodsReceiptView> PostReceiptAsync(
        ProcurementDbContext database,
        IStockMovementPostings stockMovements,
        IItemCatalog items,
        ITrackingDirectory tracking,
        ILegalEntityDirectory legalEntities,
        IWarehouseDirectory warehouses,
        IExchangeRateReader fxRates,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        Guid tenantId,
        Guid goodsReceiptId,
        CancellationToken cancellationToken)
    {
        database.ChangeTracker.Clear();

        var receipt = await database.GoodsReceipts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == goodsReceiptId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No goods receipt matches the identifier.");

        var initialLines = await database.GoodsReceiptLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.GoodsReceiptId == goodsReceiptId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

        if (receipt.Status == GoodsReceiptStatuses.Posted)
        {
            return GoodsReceiptQueries.View(receipt, initialLines);
        }

        if (receipt.Status != GoodsReceiptStatuses.Open)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A goods receipt in {receipt.Status} cannot be posted.",
                new Dictionary<string, string> { ["status"] = receipt.Status });
        }

        var entity = await legalEntities.Get(receipt.LegalEntityId, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.goods_receipts
            WHERE tenant_id = {tenantId} AND id = {goodsReceiptId}
            FOR UPDATE
            """,
            cancellationToken);

        var lockedReceipt = await database.GoodsReceipts
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == goodsReceiptId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No goods receipt matches the identifier.");

        if (lockedReceipt.Status == GoodsReceiptStatuses.Posted)
        {
            var existingPostedLines = await database.GoodsReceiptLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.GoodsReceiptId == goodsReceiptId)
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);
            await transaction.RollbackAsync(cancellationToken);
            return GoodsReceiptQueries.View(lockedReceipt, existingPostedLines);
        }

        if (lockedReceipt.Status != GoodsReceiptStatuses.Open)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A goods receipt in {lockedReceipt.Status} cannot be posted.",
                new Dictionary<string, string> { ["status"] = lockedReceipt.Status });
        }

        await ProcurementScope.EnsureWarehouseAsync(
            warehouses,
            tenantId,
            lockedReceipt.LegalEntityId,
            lockedReceipt.WarehouseId,
            lockedReceipt.StorageLocationId,
            cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(
            database,
            tenantId,
            lockedReceipt.PurchaseOrderId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        if (order.LegalEntityId != lockedReceipt.LegalEntityId)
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

        var orderLines = await PurchaseOrderQueries.LockLinesAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);
        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var trackedLines = await database.GoodsReceiptLines
            .Where(x => x.TenantId == tenantId && x.GoodsReceiptId == goodsReceiptId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

        if (trackedLines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A goods receipt requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var plannedByOrderLine = new Dictionary<Guid, decimal>();

        foreach (var line in trackedLines)
        {
            if (!orderLineById.TryGetValue(line.PurchaseOrderLineId, out var orderLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = line.PurchaseOrderLineId.ToString() });
            }

            if (line.ItemId != orderLine.ItemId)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "The goods receipt line item does not match the purchase order line.",
                    new Dictionary<string, string>
                    {
                        ["purchaseOrderLineId"] = line.PurchaseOrderLineId.ToString(),
                        ["itemId"] = line.ItemId.ToString()
                    });
            }

            if (!string.Equals(line.Uom, orderLine.Uom, StringComparison.OrdinalIgnoreCase))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_UOM_MISMATCH,
                    $"The receipt line is in {line.Uom} but the purchase order line is in {orderLine.Uom}.",
                    new Dictionary<string, string> { ["uom"] = orderLine.Uom });
            }

            if (line.Quantity <= 0m || line.RejectedQuantity < 0m || line.RejectedQuantity > line.Quantity)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                    "The receipt line quantity must be positive and its rejected quantity must lie between zero and the quantity.",
                    new Dictionary<string, string>
                    {
                        ["lineNumber"] = line.LineNumber.ToString(),
                        ["quantity"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["rejectedQuantity"] = line.RejectedQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            if (line.StorageLocationId is { } lineLocationId)
            {
                await ProcurementScope.EnsureLocationAsync(warehouses, lockedReceipt.WarehouseId, lineLocationId, cancellationToken);
            }

            var plannedAccepted = Amounts.RoundQuantity(line.Quantity - line.RejectedQuantity);
            plannedByOrderLine[line.PurchaseOrderLineId] = Amounts.RoundQuantity(
                plannedByOrderLine.GetValueOrDefault(line.PurchaseOrderLineId) + plannedAccepted);
        }

        var receiptSettings = await database.ProcurementSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == lockedReceipt.LegalEntityId,
                cancellationToken);
        var overReceiptTolerancePercent = receiptSettings?.OverReceiptTolerancePercent ?? 0m;

        foreach (var (orderLineId, plannedAccepted) in plannedByOrderLine)
        {
            var orderLine = orderLineById[orderLineId];
            var remaining = PurchaseOrderQueries.Remaining(orderLine);
            var tolerance = ProcurementTolerances.OverReceiptAllowance(
                orderLine.OrderedQuantity,
                overReceiptTolerancePercent);
            var allowed = Amounts.RoundQuantity(remaining + tolerance);

            if (plannedAccepted > allowed)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_OVER_RECEIPT,
                    "The accepted quantity exceeds the remaining quantity plus the legal-entity over-receipt tolerance of the purchase order line.",
                    new Dictionary<string, string>
                    {
                        ["purchaseOrderLineId"] = orderLineId.ToString(),
                        ["remaining"] = allowed.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = plannedAccepted.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["overReceiptTolerancePercent"] = overReceiptTolerancePercent.ToString("0.0000", CultureInfo.InvariantCulture)
                    });
            }
        }

        var movementSourceLines = trackedLines;
        var receiptCurrency = trackedLines[0].Currency;

        if (!string.IsNullOrWhiteSpace(receiptCurrency)
            && !string.Equals(receiptCurrency, entity.BaseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            var receivedOn = DateOnly.FromDateTime(lockedReceipt.ReceivedAt.UtcDateTime);
            var rate = await fxRates.GetRateAsync(
                tenantId,
                receiptCurrency,
                entity.BaseCurrency,
                receivedOn,
                cancellationToken);

            if (rate is null)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                    $"No {receiptCurrency}->{entity.BaseCurrency} exchange rate is effective on or before {receivedOn:yyyy-MM-dd}; the receipt stays open until the rate is recorded.",
                    new Dictionary<string, string>
                    {
                        ["currency"] = $"An exchange rate {receiptCurrency}->{entity.BaseCurrency}."
                    });
            }

            movementSourceLines = trackedLines
                .Select(line => line with
                {
                    UnitCost = Amounts.ConvertCurrency(line.UnitCost, rate.Value),
                    LandedCostAmount = Amounts.ConvertCurrency(line.LandedCostAmount, rate.Value)
                })
                .ToList();
        }

        var itemSnapshots = (await items.GetMany(
                tenantId,
                trackedLines.Select(x => x.ItemId).Distinct().ToList(),
                cancellationToken))
            .ToDictionary(x => x.ItemId);
        var receiptBusinessDate = Format.BusinessDate(entity.TimeZone, lockedReceipt.ReceivedAt);
        var lotDefaults = new Dictionary<Guid, (string? LotCode, DateTimeOffset? LotExpiresAt)>();
        var receiptLots = await tracking.FindLots(
            trackedLines.Where(x => x.LotId is not null).Select(x => x.LotId!.Value).ToList(),
            cancellationToken);

        foreach (var line in trackedLines)
        {
            if (line.LotId is not { } lotId)
            {
                continue;
            }

            if (!receiptLots.TryGetValue(lotId, out var lot))
            {
                continue;
            }

            var item = itemSnapshots.GetValueOrDefault(line.ItemId);
            var defaultExpiry = item?.ShelfLifeDays is { } shelfLifeDays && lot.ExpiresAt is null
                ? Format.ShelfLifeExpiry(entity.TimeZone, receiptBusinessDate, shelfLifeDays)
                : (DateTimeOffset?)null;

            lotDefaults[line.Id] = (lot.Code, defaultExpiry);
        }

        var movementLines = BuildMovementLines(lockedReceipt.WarehouseId, movementSourceLines, lotDefaults);

        var movement = await stockMovements.PostGoodsReceipt(
            new StockMovementRequest(
                $"goods-receipt:{lockedReceipt.Id}",
                lockedReceipt.LegalEntityId,
                new DocumentReference("Procurement", "goods_receipt", lockedReceipt.Id),
                movementLines,
                lockedReceipt.Number),
            cancellationToken);

        var outcomes = new List<PostedLineOutcome>(trackedLines.Count);
        var acceptedByOrderLine = new Dictionary<Guid, decimal>();
        var movementIndex = 0;
        Guid? headerLocationId = null;

        foreach (var line in trackedLines)
        {
            var count = line.SerialIds.Length == 0 ? 1 : line.SerialIds.Length;

            if (movementIndex + count > movement.Lines.Count
                || movementIndex + count > movement.StorageLocationIds.Count)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                    "The stock posting result does not cover every receipt line.",
                    new Dictionary<string, string> { ["goodsReceiptId"] = goodsReceiptId.ToString() });
            }

            var slice = movement.Lines.Skip(movementIndex).Take(count).ToList();
            var accepted = Amounts.RoundQuantity(slice.Sum(x => x.AcceptedQuantity));
            var rejected = Amounts.RoundQuantity(slice.Sum(x => x.RejectedQuantity));

            if (Amounts.RoundQuantity(accepted + rejected) != Amounts.RoundQuantity(line.Quantity))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                    "The stock posting quantities do not reconcile with the receipt line.",
                    new Dictionary<string, string>
                    {
                        ["lineNumber"] = line.LineNumber.ToString(),
                        ["quantity"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["acceptedQuantity"] = accepted.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["rejectedQuantity"] = rejected.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }

            var resolvedLocationId = movement.StorageLocationIds[movementIndex];
            var requestedLocation = line.StorageLocationId;
            var usesHeader = requestedLocation is null
                || (lockedReceipt.StorageLocationId is { } headerId && requestedLocation == headerId);

            if (headerLocationId is null && usesHeader)
            {
                headerLocationId = resolvedLocationId;
            }

            acceptedByOrderLine[line.PurchaseOrderLineId] = Amounts.RoundQuantity(
                acceptedByOrderLine.GetValueOrDefault(line.PurchaseOrderLineId) + accepted);
            outcomes.Add(new PostedLineOutcome(
                line,
                accepted,
                rejected,
                slice[0].StockStatus,
                resolvedLocationId));
            movementIndex += count;
        }

        if (movementIndex != movement.Lines.Count)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_POSTING_REPLAY_FAILED,
                "The stock posting result carries movements outside the receipt lines.",
                new Dictionary<string, string> { ["goodsReceiptId"] = goodsReceiptId.ToString() });
        }

        var totalAccepted = 0m;

        foreach (var (orderLineId, accepted) in acceptedByOrderLine)
        {
            if (!orderLineById.TryGetValue(orderLineId, out var orderLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = orderLineId.ToString() });
            }

            if (accepted > 0m)
            {
                var remaining = PurchaseOrderQueries.Remaining(orderLine);
                var tolerance = ProcurementTolerances.OverReceiptAllowance(
                    orderLine.OrderedQuantity,
                    overReceiptTolerancePercent);
                var allowed = Amounts.RoundQuantity(remaining + tolerance);

                if (accepted > allowed)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_OVER_RECEIPT,
                        "The accepted quantity exceeds the remaining quantity plus the legal-entity over-receipt tolerance of the purchase order line.",
                        new Dictionary<string, string>
                        {
                            ["purchaseOrderLineId"] = orderLineId.ToString(),
                            ["remaining"] = allowed.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["requested"] = accepted.ToString("0.000000", CultureInfo.InvariantCulture),
                            ["overReceiptTolerancePercent"] = overReceiptTolerancePercent.ToString("0.0000", CultureInfo.InvariantCulture)
                        });
                }
            }

            var updatedLine = orderLine with
            {
                ReceivedQuantity = Amounts.RoundQuantity(orderLine.ReceivedQuantity + accepted)
            };
            database.Entry(orderLine).CurrentValues.SetValues(updatedLine);
            orderLineById[orderLineId] = updatedLine;
            totalAccepted = Amounts.RoundQuantity(totalAccepted + accepted);
        }

        var fullyReceived = orderLineById.Values.All(x => PurchaseOrderQueries.Remaining(x) <= 0);
        var nextStatus = order.Status;

        if (fullyReceived)
        {
            nextStatus = PurchaseOrderStatuses.FullyReceived;
            PurchaseOrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }
        else if (order.Status == PurchaseOrderStatuses.Issued && totalAccepted > 0)
        {
            nextStatus = PurchaseOrderStatuses.PartiallyReceived;
            PurchaseOrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            UpdatedAt = now
        };
        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        var updatedReceipt = lockedReceipt with
        {
            Status = GoodsReceiptStatuses.Posted,
            StockPostingId = movement.PostingId,
            StorageLocationId = lockedReceipt.StorageLocationId
                ?? headerLocationId
                ?? outcomes.Select(x => x.ResolvedLocationId).FirstOrDefault(),
            PostedAt = now
        };
        database.Entry(lockedReceipt).CurrentValues.SetValues(updatedReceipt);

        var postedLines = new List<GoodsReceiptLine>(outcomes.Count);

        foreach (var outcome in outcomes)
        {
            var updatedLine = outcome.Line with
            {
                StorageLocationId = outcome.ResolvedLocationId,
                RejectedQuantity = outcome.Rejected
            };
            database.Entry(outcome.Line).CurrentValues.SetValues(updatedLine);
            postedLines.Add(updatedLine);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The goods receipt was updated by another request.",
                new Dictionary<string, string> { ["goodsReceiptId"] = goodsReceiptId.ToString() });
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The goods receipt was updated by another request.",
                new Dictionary<string, string> { ["goodsReceiptId"] = goodsReceiptId.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "GoodsReceipt",
                updatedReceipt.Id,
                updatedReceipt.LegalEntityId,
                null,
                new
                {
                    updatedReceipt.Number,
                    updatedReceipt.PurchaseOrderId,
                    updatedReceipt.StockPostingId,
                    status = updatedReceipt.Status,
                    lineCount = postedLines.Count,
                    quantity = postedLines.Sum(x => x.Quantity),
                    rejectedQuantity = postedLines.Sum(x => x.RejectedQuantity)
                }),
            cancellationToken);

        return GoodsReceiptQueries.View(updatedReceipt, postedLines);
    }

    private static List<StockMovementLine> BuildMovementLines(
        Guid warehouseId,
        IEnumerable<GoodsReceiptLine> lines,
        IReadOnlyDictionary<Guid, (string? LotCode, DateTimeOffset? LotExpiresAt)> lotDefaults)
    {
        var movementLines = new List<StockMovementLine>();

        foreach (var line in lines.OrderBy(x => x.LineNumber))
        {
            var lotDefault = lotDefaults.GetValueOrDefault(line.Id);

            if (line.SerialIds.Length == 0)
            {
                movementLines.Add(new StockMovementLine(
                    line.ItemId,
                    line.Quantity,
                    line.Uom,
                    warehouseId,
                    line.StorageLocationId,
                    line.UnitCost,
                    line.LotId,
                    LotCode: lotDefault.LotCode,
                    LotExpiresAt: lotDefault.LotExpiresAt,
                    RejectedQuantity: line.RejectedQuantity > 0 ? line.RejectedQuantity : null,
                    LandedCostAmount: line.LandedCostAmount > 0 ? line.LandedCostAmount : null,
                    Ownership: line.Ownership,
                    OwnerPartyId: line.OwnerPartyId));
                continue;
            }

            var serialLanded = line.LandedCostAmount > 0
                ? Amounts.RoundMoney(line.LandedCostAmount / line.SerialIds.Length)
                : 0m;
            var allocatedLanded = 0m;

            foreach (var (serialId, serialIndex) in line.SerialIds.Select((id, index) => (id, index)))
            {
                var landed = serialLanded;

                if (serialIndex == line.SerialIds.Length - 1)
                {
                    landed = Amounts.RoundMoney(line.LandedCostAmount - allocatedLanded);
                }

                allocatedLanded = Amounts.RoundMoney(allocatedLanded + landed);
                movementLines.Add(new StockMovementLine(
                    line.ItemId,
                    1m,
                    line.Uom,
                    warehouseId,
                    line.StorageLocationId,
                    line.UnitCost,
                    line.LotId,
                    serialId,
                    LotCode: lotDefault.LotCode,
                    LotExpiresAt: lotDefault.LotExpiresAt,
                    LandedCostAmount: landed > 0 ? landed : null,
                    Ownership: line.Ownership,
                    OwnerPartyId: line.OwnerPartyId));
            }
        }

        return movementLines;
    }

    private static async Task<Dictionary<Guid, decimal>> PendingOpenAcceptedAsync(
        ProcurementDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> purchaseOrderLineIds,
        CancellationToken cancellationToken)
    {
        if (purchaseOrderLineIds.Count == 0)
        {
            return [];
        }

        var ids = purchaseOrderLineIds.ToList();
        var lines = await (
            from receiptLine in database.GoodsReceiptLines.AsNoTracking()
            join receipt in database.GoodsReceipts.AsNoTracking()
                on receiptLine.GoodsReceiptId equals receipt.Id
            where receiptLine.TenantId == tenantId
                && receipt.TenantId == tenantId
                && receipt.Status == GoodsReceiptStatuses.Open
                && ids.Contains(receiptLine.PurchaseOrderLineId)
            select receiptLine).ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.PurchaseOrderLineId)
            .ToDictionary(
                x => x.Key,
                x => Amounts.RoundQuantity(x.Sum(line => line.Quantity - line.RejectedQuantity)));
    }

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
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

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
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
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var receipt = await GoodsReceiptQueries.FindAsync(database, tenantId, goodsReceiptId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No goods receipt matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, receipt.LegalEntityId, cancellationToken);

        var lines = await GoodsReceiptQueries.LinesAsync(database, tenantId, goodsReceiptId, cancellationToken);
        return Results.Ok(GoodsReceiptQueries.View(receipt, lines));
    }

    private sealed record PostedLineOutcome(
        GoodsReceiptLine Line,
        decimal Accepted,
        decimal Rejected,
        string StockStatus,
        Guid ResolvedLocationId);
}
