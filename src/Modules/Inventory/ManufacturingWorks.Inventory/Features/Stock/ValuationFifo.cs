using System.Globalization;

namespace ManufacturingWorks.Inventory;

internal sealed record FifoAllocation(
    Guid LayerId,
    decimal Quantity,
    decimal UnitCost,
    decimal Value,
    decimal RemainingQuantity,
    decimal RemainingValue,
    DateTimeOffset ReceivedAt,
    DateTimeOffset CreatedAt);

internal static class ValuationFifo
{
    internal static decimal ReceiptValue(decimal quantity, decimal unitCost, decimal landedCost) =>
        Valuation.RoundValue(Valuation.ReceiptValue(quantity, unitCost) + Math.Max(0m, landedCost));

    internal static decimal UnitCost(decimal quantity, decimal value) =>
        quantity == 0 ? 0 : Valuation.UnitCost(quantity, value);

    internal static decimal AllocatedValue(decimal remainingQuantity, decimal remainingValue, decimal quantity)
    {
        if (quantity <= 0 || remainingQuantity <= 0)
        {
            return 0;
        }

        return quantity >= remainingQuantity
            ? remainingValue
            : Valuation.RoundValue(remainingValue * quantity / remainingQuantity);
    }

    internal static IReadOnlyList<FifoAllocation> Allocate(
        IReadOnlyList<InventoryCostLayer> layers,
        decimal quantity)
    {
        var required = Amounts.RoundQuantity(quantity);

        if (required <= 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_QUANTITY_INVALID,
                "A FIFO issue requires a positive quantity.",
                new Dictionary<string, string> { ["quantity"] = required.ToString("0.000000", CultureInfo.InvariantCulture) });
        }

        var allocations = new List<FifoAllocation>();
        var remaining = required;

        foreach (var layer in layers
                     .Where(x => x.RemainingQuantity > 0)
                     .OrderBy(x => x.ReceivedAt)
                     .ThenBy(x => x.CreatedAt)
                     .ThenBy(x => x.Id))
        {
            if (remaining <= 0)
            {
                break;
            }

            var take = Amounts.RoundQuantity(Math.Min(layer.RemainingQuantity, remaining));

            if (take <= 0)
            {
                continue;
            }

            var value = AllocatedValue(layer.RemainingQuantity, layer.RemainingValue, take);
            var quantityAfter = Amounts.RoundQuantity(layer.RemainingQuantity - take);
            var valueAfter = quantityAfter == 0
                ? 0
                : Valuation.RoundValue(layer.RemainingValue - value);

            allocations.Add(new FifoAllocation(
                layer.Id,
                take,
                UnitCost(take, value),
                value,
                quantityAfter,
                valueAfter,
                layer.ReceivedAt,
                layer.CreatedAt));

            remaining = Amounts.RoundQuantity(remaining - take);
        }

        if (remaining > 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                "The issue exceeds the remaining FIFO cost layers of the stock key.",
                new Dictionary<string, string>
                {
                    ["onHand"] = Amounts.RoundQuantity(required - remaining).ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = required.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        return allocations;
    }

    internal static decimal TotalValue(IEnumerable<FifoAllocation> allocations) =>
        Valuation.RoundValue(allocations.Sum(x => x.Value));
}
