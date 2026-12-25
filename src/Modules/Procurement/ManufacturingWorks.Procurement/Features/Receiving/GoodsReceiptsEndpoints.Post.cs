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
                "status",
                receipt.Status);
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
                "status",
                lockedReceipt.Status);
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
                "lines",
                "At least one line.");
        }

        var plannedByOrderLine = new Dictionary<Guid, decimal>();

        foreach (var line in trackedLines)
        {
            if (!orderLineById.TryGetValue(line.PurchaseOrderLineId, out var orderLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    "purchaseOrderLineId",
                    line.PurchaseOrderLineId.ToString());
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
                    "uom",
                    orderLine.Uom);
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
                    "currency",
                    $"An exchange rate {receiptCurrency}->{entity.BaseCurrency}.");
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
                    "goodsReceiptId",
                    goodsReceiptId.ToString());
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
                "goodsReceiptId",
                goodsReceiptId.ToString());
        }

        var totalAccepted = 0m;

        foreach (var (orderLineId, accepted) in acceptedByOrderLine)
        {
            if (!orderLineById.TryGetValue(orderLineId, out var orderLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    "purchaseOrderLineId",
                    orderLineId.ToString());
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
                "goodsReceiptId",
                goodsReceiptId.ToString());
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The goods receipt was updated by another request.",
                "goodsReceiptId",
                goodsReceiptId.ToString());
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

    private sealed record PostedLineOutcome(
        GoodsReceiptLine Line,
        decimal Accepted,
        decimal Rejected,
        string StockStatus,
        Guid ResolvedLocationId);
}
