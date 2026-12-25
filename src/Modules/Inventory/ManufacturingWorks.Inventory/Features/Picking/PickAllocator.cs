
namespace ManufacturingWorks.Inventory;

internal sealed record AvailableStockRow(
    Guid StorageLocationId,
    string LocationCode,
    int PickPriority,
    Guid? LotId,
    DateTimeOffset? LotExpiresAt,
    Guid? SerialId,
    decimal AvailableQuantity);

internal sealed record PickAllocationLine(
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    decimal Quantity);

internal sealed record PutawayCandidate(
    Guid StorageLocationId,
    string Code,
    string? Zone,
    int PutawayPriority,
    decimal CurrentQuantity,
    decimal? CapacityQuantity,
    bool IsDefault);

internal static class DirectedWarehousePlanner
{
    internal static IReadOnlyList<PickAllocationLine> Allocate(
        IReadOnlyList<AvailableStockRow> rows,
        decimal quantity)
    {
        var remaining = Amounts.RoundQuantity(quantity);
        var allocations = new List<PickAllocationLine>();

        foreach (var row in rows
                     .Where(x => x.AvailableQuantity > 0)
                     .OrderBy(x => x.PickPriority)
                     .ThenBy(x => x.LotExpiresAt ?? DateTimeOffset.MaxValue)
                     .ThenBy(x => x.LocationCode, StringComparer.Ordinal)
                     .ThenBy(x => x.LotId?.ToString("N") ?? "", StringComparer.Ordinal)
                     .ThenBy(x => x.SerialId?.ToString("N") ?? "", StringComparer.Ordinal))
        {
            if (remaining <= 0)
            {
                break;
            }

            var taken = Amounts.RoundQuantity(Math.Min(row.AvailableQuantity, remaining));
            allocations.Add(new PickAllocationLine(row.StorageLocationId, row.LotId, row.SerialId, taken));
            remaining = Amounts.RoundQuantity(remaining - taken);
        }

        return allocations;
    }

    internal static IReadOnlyList<PutawayCandidate> RankPutaway(
        IReadOnlyList<PutawayCandidate> candidates,
        decimal quantity,
        Guid? preferredLocationId)
    {
        var ranked = candidates
            .Where(candidate => candidate.CapacityQuantity is null
                || Amounts.RoundQuantity(candidate.CurrentQuantity + quantity) <= candidate.CapacityQuantity.Value)
            .ToList();

        ranked.Sort((left, right) =>
        {
            var preferred = PreferredRank(left, preferredLocationId).CompareTo(PreferredRank(right, preferredLocationId));

            if (preferred != 0)
            {
                return preferred;
            }

            var priority = left.PutawayPriority.CompareTo(right.PutawayPriority);

            if (priority != 0)
            {
                return priority;
            }

            var occupancy = left.CurrentQuantity.CompareTo(right.CurrentQuantity);

            if (occupancy != 0)
            {
                return occupancy;
            }

            return string.Compare(left.Code, right.Code, StringComparison.Ordinal);
        });

        return ranked;

        static int PreferredRank(PutawayCandidate candidate, Guid? preferredLocationId) =>
            preferredLocationId is { } preferred && candidate.StorageLocationId == preferred ? 0 : 1;
    }
}
