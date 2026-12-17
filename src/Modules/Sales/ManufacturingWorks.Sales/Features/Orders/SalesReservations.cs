using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static class SalesReservations
{
    internal static async Task<List<SalesOrderLineReservation>> EnsureOpenAsync(
        SalesDbContext database,
        Guid tenantId,
        IReadOnlyCollection<SalesOrderLine> lines,
        CancellationToken cancellationToken)
    {
        if (lines.Count == 0)
        {
            return [];
        }

        var lineIds = lines.Select(x => x.Id).ToList();

        var rows = await database.SalesOrderLineReservations
            .Where(x => x.TenantId == tenantId && lineIds.Contains(x.SalesOrderLineId) && x.Quantity > 0)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        foreach (var line in lines)
        {
            if (line.ReservationId is not { } reservationId
                || line.ReservedQuantity <= 0
                || rows.Any(x => x.SalesOrderLineId == line.Id))
            {
                continue;
            }

            var legacy = new SalesOrderLineReservation
            {
                Id = Guid.NewGuid(),
                TenantId = line.TenantId,
                SalesOrderLineId = line.Id,
                ReservationId = reservationId,
                Quantity = line.ReservedQuantity,
                CreatedAt = DateTimeOffset.UtcNow,
            };

            database.SalesOrderLineReservations.Add(legacy);
            rows.Add(legacy);
        }

        return rows;
    }
}
