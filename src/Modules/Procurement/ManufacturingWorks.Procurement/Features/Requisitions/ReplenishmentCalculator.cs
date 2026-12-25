namespace ManufacturingWorks.Procurement;

internal static class ReplenishmentCalculator
{
    internal static decimal? OrderQuantity(
        decimal available,
        decimal? safetyStock,
        decimal? minimumOrderQuantity,
        decimal? lotMultipleQuantity)
    {
        if (safetyStock < 0m || minimumOrderQuantity < 0m || lotMultipleQuantity < 0m)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Replenishment settings must be non-negative quantities.");
        }

        if (safetyStock is not { } safety)
        {
            return null;
        }

        var shortage = Amounts.RoundQuantity(safety - available);

        if (shortage <= 0m)
        {
            return null;
        }

        var quantity = minimumOrderQuantity is { } minimum && minimum > shortage
            ? minimum
            : shortage;

        if (lotMultipleQuantity is { } multiple && multiple > 0m)
        {
            quantity = decimal.Ceiling(quantity / multiple) * multiple;
        }

        return Amounts.RoundQuantity(quantity);
    }
}
