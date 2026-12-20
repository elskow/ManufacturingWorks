using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Manufacturing;

internal static class CapacityCalculator
{
    internal static int IsoDayOfWeek(DateOnly date) =>
        date.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)date.DayOfWeek;

    internal static (decimal Minutes, string Source) AvailableOn(
        DateOnly date,
        IReadOnlyDictionary<int, decimal> weeklyCapacity,
        IReadOnlyDictionary<DateOnly, decimal> exceptions)
    {
        if (exceptions.TryGetValue(date, out var exceptionMinutes))
        {
            return (exceptionMinutes, "exception");
        }

        if (weeklyCapacity.TryGetValue(IsoDayOfWeek(date), out var weeklyMinutes))
        {
            return (weeklyMinutes, "weekly");
        }

        return (0m, "none");
    }

    internal static decimal RequiredMinutes(decimal setupMinutes, decimal runTimeMinutesPerUnit, decimal quantity) =>
        Amounts.RoundQuantity(setupMinutes + (runTimeMinutesPerUnit * quantity));

    internal static decimal UtilizationPercent(decimal plannedMinutes, decimal availableMinutes) =>
        availableMinutes <= 0
            ? 0m
            : Math.Round(plannedMinutes * 100m / availableMinutes, 2, MidpointRounding.AwayFromZero);
}
