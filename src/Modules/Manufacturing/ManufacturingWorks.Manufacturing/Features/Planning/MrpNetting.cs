using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Manufacturing;

internal static class MrpNetting
{
    internal static decimal NetRequirement(decimal demand, decimal available, decimal safetyStock) =>
        Amounts.RoundQuantity(Math.Max(0m, demand + safetyStock - available));

    internal static decimal LotSize(decimal netRequirement, decimal? minimumQuantity, decimal? lotMultiple)
    {
        if (netRequirement <= 0m)
        {
            return 0m;
        }

        var quantity = Math.Max(netRequirement, minimumQuantity ?? 0m);

        if (lotMultiple is { } multiple && multiple > 0m)
        {
            quantity = Math.Ceiling(quantity / multiple) * multiple;
        }

        return Amounts.RoundQuantity(quantity);
    }
}
