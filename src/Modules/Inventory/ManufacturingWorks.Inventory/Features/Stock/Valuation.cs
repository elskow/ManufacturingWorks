namespace ManufacturingWorks.Inventory;

internal static class Valuation
{
    internal static decimal RoundValue(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);

    internal static decimal UnitCost(decimal quantity, decimal value) =>
        quantity == 0 ? 0 : RoundValue(value / quantity);

    internal static decimal MovingAverage(
        decimal priorQuantity,
        decimal priorValue,
        decimal receiptQuantity,
        decimal receiptValue)
    {
        var quantity = priorQuantity + receiptQuantity;

        return quantity == 0 ? 0 : RoundValue((priorValue + receiptValue) / quantity);
    }

    internal static decimal IssueValue(decimal quantity, decimal unitCost) =>
        RoundValue(quantity * unitCost);

    internal static decimal ReceiptValue(decimal quantity, decimal unitCost) =>
        RoundValue(quantity * unitCost);
}
