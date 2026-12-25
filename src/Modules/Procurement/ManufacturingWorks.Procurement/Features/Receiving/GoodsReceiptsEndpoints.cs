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
                "warehouseId",
                "Required.");
        }

        if (body.StorageLocationId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A storage location identifier must not be empty.",
                "storageLocationId",
                "Omit to use the warehouse default.");
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A goods receipt requires at least one line.",
                "lines",
                "At least one line.");
        }

        await scopeAuthorizer.DemandWarehouse(ProcurementPermissions.ReceiptPost, body.WarehouseId, cancellationToken);

        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = ProcurementRequest.RequestFingerprint(body);
        var replay = await ProcurementIdempotency.FindAsync(
            database,
            tenantId,
            "goods_receipt",
            idempotencyKey,
            cancellationToken);

        if (replay is not null)
        {
            ProcurementIdempotency.EnsureMatch(replay, fingerprint);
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
                "legalEntityId",
                order.LegalEntityId.ToString());
        }

        if (order.Status is not (PurchaseOrderStatuses.Issued or PurchaseOrderStatuses.PartiallyReceived))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A purchase order in {order.Status} cannot receive.",
                "status",
                order.Status);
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

        var concurrentReplay = await ProcurementIdempotency.FindAsync(
            database,
            tenantId,
            "goods_receipt",
            idempotencyKey,
            cancellationToken);

        if (concurrentReplay is not null)
        {
            ProcurementIdempotency.EnsureMatch(concurrentReplay, fingerprint);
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
                    "purchaseOrderLineId",
                    line.PurchaseOrderLineId.ToString());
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
                    "rejectedQuantity",
                    rejectedBase.ToString("0.000000", CultureInfo.InvariantCulture));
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
                    "lines.ownership",
                    "owned, or consignment with an ownerPartyId.");
            }

            if (line.LotId is not null && !string.IsNullOrWhiteSpace(line.LotCode))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_TRACKING_AMBIGUOUS,
                    "A receipt line carries either a lot identifier or a lot code, not both.",
                    "lotCode",
                    "Use a lot code or a lot identifier.");
            }

            if (line.LotId is not null && !item.Tracking.LotTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                    $"The item {item.Code} is not lot-tracked.",
                    "lotId",
                    "The item is not lot-tracked.");
            }

            if (!string.IsNullOrWhiteSpace(line.LotCode) && !item.Tracking.LotTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                    $"The item {item.Code} is not lot-tracked.",
                    "lotCode",
                    "The item is not lot-tracked.");
            }

            if (!string.IsNullOrWhiteSpace(line.SerialCode) && !item.Tracking.SerialTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                    $"The item {item.Code} is not serial-tracked.",
                    "serialCode",
                    "The item is not serial-tracked.");
            }

            var lotId = line.LotId;

            if (line.LotId is { } explicitLotId)
            {
                if (!lotReferences.TryGetValue(explicitLotId, out var explicitLot))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_NOT_FOUND,
                        "No lot matches the identifier.",
                        "lotId",
                        explicitLotId.ToString());
                }

                if (explicitLot.ItemId != orderLine.ItemId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_LOT_ITEM_MISMATCH,
                        "The lot belongs to another item.",
                        "lotId",
                        explicitLotId.ToString());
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
                    "serialIds",
                    "Duplicate serial number.");
            }

            var serialIds = suppliedSerialIds.Distinct().ToArray();

            if (!string.IsNullOrWhiteSpace(line.SerialCode) && serialIds.Length > 0)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_TRACKING_AMBIGUOUS,
                    "A receipt line carries either serial identifiers or a serial code, not both.",
                    "serialCode",
                    "Use a serial code or serial identifiers.");
            }

            if (!string.IsNullOrWhiteSpace(line.SerialCode))
            {
                if (acceptedOrdered != 1m)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_SERIAL_QUANTITY_INVALID,
                        "A serial code receipt line carries a quantity of exactly one.",
                        "quantity",
                        acceptedOrdered.ToString("0.000000", CultureInfo.InvariantCulture));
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
                        "serialIds",
                        serialId.ToString());
                }

                if (serialReference.ItemId != orderLine.ItemId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_ITEM_MISMATCH,
                        "A serial number belongs to another item.",
                        "serialIds",
                        serialId.ToString());
                }

                if (lotId is { } expectedLotId
                    && serialReference.LotId is { } serialLotId
                    && serialLotId != expectedLotId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_LOT_MISMATCH,
                        "A serial number belongs to another lot.",
                        "serialIds",
                        serialId.ToString());
                }

                if (!seenSerialIds.Add(serialId))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_DUPLICATE,
                        "A serial number appears more than once on the receipt.",
                        "serialIds",
                        serialId.ToString());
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
                    "serialIds",
                    "The item is not serial-tracked.");
            }

            if (line.StorageLocationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A storage location identifier must not be empty.",
                    "lines.storageLocationId",
                    "Omit to use the warehouse default.");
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
            ProcurementOutbox.Publish(
                database,
                tenantId,
                "GoodsReceiptRequested",
                eventId => new
                {
                    eventId,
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
                requestCorrelationId);
        }
        ProcurementIdempotency.Record(
            database,
            tenantId,
            "goods_receipt",
            idempotencyKey,
            receiptId,
            now,
            fingerprint);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var existing = await ProcurementIdempotency.FindAsync(
                database,
                tenantId,
                "goods_receipt",
                idempotencyKey,
                cancellationToken);

            if (existing is null)
            {
                throw;
            }

            ProcurementIdempotency.EnsureMatch(existing, fingerprint);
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

        var page = Paging.Meta(rows, hasMore, x => x.Id);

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
}
