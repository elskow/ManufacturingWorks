using ManufacturingWorks.Contracts.Inventory;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal sealed class ProductionReserveDemandSource(ManufacturingDbContext database) : IReserveDemandSource
{
    private static readonly HashSet<string> ReservableStatuses = new(StringComparer.Ordinal)
    {
        ProductionOrderStatuses.Released,
        ProductionOrderStatuses.InProgress,
    };

    public string Module => "Manufacturing";

    public async Task<IReadOnlyList<ReservationDemandDocument>> Search(
        Guid tenantId,
        Guid legalEntityId,
        string? query,
        int limit,
        CancellationToken cancellationToken)
    {
        var statuses = ReservableStatuses.ToArray();

        var orders = database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && statuses.Contains(x.Status));

        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = $"%{query.Trim()}%";
            orders = orders.Where(x => EF.Functions.ILike(x.OrderNumber, pattern));
        }

        var rows = await orders
            .OrderBy(x => x.OrderNumber)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken);

        return rows
            .Select(order => new ReservationDemandDocument(
                order.LegalEntityId,
                Module,
                "production_order",
                order.Id,
                order.OrderNumber,
                order.Status,
                true))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, ReservationDemandDocument>> Find(
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken)
    {
        if (documentIds.Count == 0)
        {
            return new Dictionary<Guid, ReservationDemandDocument>();
        }

        var rows = await database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && documentIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(
            order => order.Id,
            order => new ReservationDemandDocument(
                order.LegalEntityId,
                Module,
                "production_order",
                order.Id,
                order.OrderNumber,
                order.Status,
                ReservableStatuses.Contains(order.Status)));
    }
}
