using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Procurement;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class PurchaseOrderInvoicing(
    ProcurementDbContext database,
    IItemCatalog items,
    IUomConverter uomConverter) : IPurchaseOrderInvoicing
{
    private const string Operation = "supplier_invoice_match";

    public async Task RecordSupplierInvoice(SupplierInvoiceMatchRequest request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier invoice match request is required.",
                new Dictionary<string, string> { ["request"] = "Required." });
        }

        Format.EnsureIdentifier(request.TenantId, "tenantId");
        Format.EnsureIdentifier(request.SupplierInvoiceId, "supplierInvoiceId");
        Format.EnsureIdentifier(request.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(request.SupplierId, "supplierId");

        var key = request.SupplierInvoiceId.ToString();
        var now = DateTimeOffset.UtcNow;

        var replayed = await database.IdempotencyKeys
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == request.TenantId
                    && x.Operation == Operation
                    && x.Key == key,
                cancellationToken);

        if (replayed)
        {
            return;
        }

        GoodsReceipt? receipt = null;

        if (request.GoodsReceiptId is { } goodsReceiptId)
        {
            if (goodsReceiptId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A goods receipt identifier must not be empty.",
                    new Dictionary<string, string> { ["goodsReceiptId"] = "Omit or supply a non-empty identifier." });
            }

            receipt = await database.GoodsReceipts
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == request.TenantId && x.Id == goodsReceiptId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No goods receipt matches the identifier.",
                    new Dictionary<string, string> { ["goodsReceiptId"] = goodsReceiptId.ToString() });

            if (receipt.LegalEntityId != request.LegalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_LEGAL_ENTITY_MISMATCH,
                    "The goods receipt belongs to another legal entity.",
                    new Dictionary<string, string> { ["goodsReceiptId"] = receipt.Id.ToString() });
            }

            if (request.PurchaseOrderId is { } explicitOrderId && explicitOrderId != receipt.PurchaseOrderId)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "The goods receipt belongs to another purchase order.",
                    new Dictionary<string, string>
                    {
                        ["goodsReceiptId"] = receipt.Id.ToString(),
                        ["purchaseOrderId"] = explicitOrderId.ToString()
                    });
            }

            if (!string.Equals(receipt.Status, GoodsReceiptStatuses.Posted, StringComparison.Ordinal))
            {
                throw new Rejection(
                    ProcurementRejections.ReceiptNotPosted,
                    "A supplier invoice references a goods receipt that is not posted.",
                    new Dictionary<string, string>
                    {
                        ["goodsReceiptId"] = receipt.Id.ToString(),
                        ["status"] = receipt.Status
                    });
            }
        }

        var purchaseOrderId = request.PurchaseOrderId ?? receipt?.PurchaseOrderId;

        if (purchaseOrderId is null)
        {
            return;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(
            database,
            request.TenantId,
            purchaseOrderId.Value,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "The supplier invoice references a purchase order that does not exist.",
                new Dictionary<string, string> { ["purchaseOrderId"] = purchaseOrderId.Value.ToString() });

        if (order.LegalEntityId != request.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "The supplier invoice references a purchase order of another legal entity.",
                new Dictionary<string, string> { ["purchaseOrderId"] = order.Id.ToString() });
        }

        if (order.SupplierId != request.SupplierId)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SUPPLIER_ORDER_MISMATCH,
                "The purchase order belongs to another supplier.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderId"] = order.Id.ToString(),
                    ["supplierId"] = order.SupplierId.ToString()
                });
        }

        var lines = await PurchaseOrderQueries.LockLinesAsync(
            database,
            request.TenantId,
            order.Id,
            cancellationToken);
        if (receipt is not null)
        {
            var orderLineIds = lines.Select(x => x.Id).ToHashSet();
            var receiptOrderLineIds = await database.GoodsReceiptLines
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId && x.GoodsReceiptId == receipt.Id)
                .Select(x => x.PurchaseOrderLineId)
                .ToListAsync(cancellationToken);
            if (receiptOrderLineIds.Any(x => !orderLineIds.Contains(x)))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A goods receipt line belongs to another purchase order.",
                    new Dictionary<string, string>
                    {
                        ["goodsReceiptId"] = receipt.Id.ToString(),
                        ["purchaseOrderId"] = receipt.PurchaseOrderId.ToString()
                    });
            }
        }
        var itemIds = request.Lines.Select(x => x.ItemId).Distinct().ToArray();
        var snapshots = itemIds.Length == 0
            ? new Dictionary<Guid, ItemSnapshot>()
            : (await items.GetMany(request.TenantId, itemIds, cancellationToken)).ToDictionary(x => x.ItemId);
        var state = lines.ToDictionary(
            x => x.Id,
            x => (Quantity: x.InvoicedQuantity, UnitPrice: x.InvoicedUnitPrice ?? x.UnitPrice));
        var changed = new HashSet<Guid>();
        var appliedByLine = new Dictionary<Guid, (decimal Quantity, decimal UnitPrice)>();

        void Apply(Guid lineId, decimal quantity, decimal unitPrice)
        {
            var current = state[lineId];
            var nextQuantity = Amounts.RoundQuantity(current.Quantity + quantity);
            var nextPrice = nextQuantity > 0m
                ? Amounts.RoundMoney((current.Quantity * current.UnitPrice + quantity * unitPrice) / nextQuantity)
                : unitPrice;
            state[lineId] = (nextQuantity, nextPrice);
            changed.Add(lineId);

            var prior = appliedByLine.GetValueOrDefault(lineId);
            var appliedQuantity = Amounts.RoundQuantity(prior.Quantity + quantity);
            var appliedPrice = appliedQuantity > 0m
                ? Amounts.RoundMoney((prior.Quantity * prior.UnitPrice + quantity * unitPrice) / appliedQuantity)
                : unitPrice;
            appliedByLine[lineId] = (appliedQuantity, appliedPrice);
        }

        foreach (var itemGroup in request.Lines.GroupBy(x => x.ItemId))
        {
            var itemLines = lines
                .Where(x => x.ItemId == itemGroup.Key)
                .OrderBy(x => x.LineNumber)
                .ToList();

            if (itemLines.Count == 0)
            {
                continue;
            }

            if (!snapshots.TryGetValue(itemGroup.Key, out var item))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No item matches a supplier invoice line.",
                    new Dictionary<string, string> { ["itemId"] = itemGroup.Key.ToString() });
            }

            foreach (var invoiceLine in itemGroup)
            {
                var quantity = Amounts.RoundQuantity(invoiceLine.Quantity);

                if (quantity <= 0m)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                        "A supplier invoice match line requires a positive quantity.",
                        new Dictionary<string, string> { ["quantity"] = invoiceLine.Quantity.ToString(CultureInfo.InvariantCulture) });
                }

                var remaining = await ProcurementItems.BaseQuantityAsync(
                    uomConverter,
                    request.TenantId,
                    item,
                    quantity,
                    invoiceLine.Uom,
                    cancellationToken);

                if (remaining <= 0m)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                        "A supplier invoice match line converts to a positive base quantity.",
                        new Dictionary<string, string> { ["quantity"] = remaining.ToString(CultureInfo.InvariantCulture) });
                }

                decimal? baseUnitPrice = null;
                if (invoiceLine.UnitPrice is { } suppliedPrice)
                {
                    if (suppliedPrice < 0m)
                    {
                        throw new Rejection(
                            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                            "A supplier invoice unit price must not be negative.",
                            new Dictionary<string, string> { ["unitPrice"] = suppliedPrice.ToString(CultureInfo.InvariantCulture) });
                    }

                    baseUnitPrice = Amounts.RoundMoney(suppliedPrice * quantity / remaining);
                }

                foreach (var line in itemLines)
                {
                    if (remaining <= 0m)
                    {
                        break;
                    }

                    var available = Amounts.RoundQuantity(line.OrderedQuantity - state[line.Id].Quantity);

                    if (available <= 0m)
                    {
                        continue;
                    }

                    var availableBase = await ProcurementItems.BaseQuantityAsync(
                        uomConverter,
                        request.TenantId,
                        item,
                        available,
                        line.Uom,
                        cancellationToken);

                    if (availableBase <= 0m)
                    {
                        continue;
                    }

                    var appliedBase = Amounts.RoundQuantity(Math.Min(availableBase, remaining));
                    if (appliedBase <= 0m)
                    {
                        continue;
                    }

                    var applied = await ProcurementItems.FromBaseAsync(
                        uomConverter,
                        request.TenantId,
                        item,
                        appliedBase,
                        line.Uom,
                        cancellationToken);

                    if (applied > available)
                    {
                        applied = available;
                        appliedBase = await ProcurementItems.BaseQuantityAsync(
                            uomConverter,
                            request.TenantId,
                            item,
                            applied,
                            line.Uom,
                            cancellationToken);
                    }

                    if (applied <= 0m)
                    {
                        continue;
                    }

                    appliedBase = await ProcurementItems.BaseQuantityAsync(
                        uomConverter,
                        request.TenantId,
                        item,
                        applied,
                        line.Uom,
                        cancellationToken);

                    var unitPrice = baseUnitPrice is { } basePrice
                        ? ProcurementFormat.ConvertedUnitPrice(appliedBase, applied, basePrice)
                        : line.UnitPrice;

                    Apply(line.Id, applied, unitPrice);
                    remaining = Amounts.RoundQuantity(remaining - appliedBase);
                }

                if (remaining > 0m)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                        "The invoiced quantity exceeds the ordered quantity remaining on the purchase order.",
                        new Dictionary<string, string>
                        {
                            ["purchaseOrderId"] = order.Id.ToString(),
                            ["itemId"] = itemGroup.Key.ToString(),
                            ["remaining"] = remaining.ToString("0.000000", CultureInfo.InvariantCulture)
                        });
                }
            }
        }

        foreach (var line in lines)
        {
            if (!changed.Contains(line.Id))
            {
                continue;
            }

            var next = state[line.Id];
            database.Entry(line).CurrentValues.SetValues(line with
            {
                InvoicedQuantity = next.Quantity,
                InvoicedUnitPrice = Amounts.RoundMoney(next.UnitPrice)
            });
        }

        var effectiveDate = request.EffectiveDate ?? DateOnly.FromDateTime(now.UtcDateTime);
        foreach (var (lineId, applied) in appliedByLine)
        {
            var line = lines.First(x => x.Id == lineId);
            database.PurchaseOrderInvoiceLines.Add(new PurchaseOrderInvoiceLine
            {
                Id = Guid.NewGuid(),
                TenantId = request.TenantId,
                SupplierInvoiceId = request.SupplierInvoiceId,
                PurchaseOrderId = order.Id,
                PurchaseOrderLineId = line.Id,
                ItemId = line.ItemId,
                Quantity = applied.Quantity,
                Uom = line.Uom,
                UnitPrice = applied.UnitPrice,
                EffectiveDate = effectiveDate,
                CreatedAt = now
            });
        }

        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = request.TenantId,
            Operation = Operation,
            Key = key,
            ResourceId = order.Id,
            CreatedAt = now
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
