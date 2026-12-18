using ManufacturingWorks.Contracts;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static class PlannedOrderQueries
{
    internal static Task<List<PlannedOrder>> ListAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken) =>
        database.PlannedOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.MaterialPlanId == planId)
            .OrderBy(x => x.NeedDate)
            .ThenBy(x => x.ItemId)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    internal static Task<PlannedOrder?> FindAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        Guid plannedOrderId,
        CancellationToken cancellationToken) =>
        database.PlannedOrders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.MaterialPlanId == planId
                    && x.Id == plannedOrderId,
                cancellationToken);

    internal static async Task<PlannedOrder?> LockAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        Guid plannedOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.planned_orders
            WHERE tenant_id = {tenantId}
                AND material_plan_id = {planId}
                AND id = {plannedOrderId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.PlannedOrders
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.MaterialPlanId == planId
                    && x.Id == plannedOrderId,
                cancellationToken);
    }

    internal static PlannedOrderView View(PlannedOrder order) => new(
        order.Id,
        order.MaterialPlanId,
        order.LegalEntityId,
        order.ItemId,
        Format.Quantity(order.Quantity, order.Uom),
        order.NeedDate,
        order.PeggedDemandDocument,
        order.Action,
        order.Status,
        order.ProductionOrderId,
        DefinitionRevisionIds(order),
        order.FacilityId,
        order.PlannedStart,
        order.PlannedFinish,
        order.Version,
        order.CreatedAt,
        order.UpdatedAt);

    internal static object? DefinitionRevisionIds(PlannedOrder order) =>
        order.DefinitionRevisionId is { } revisionId
            ? DefinitionRevisionIds(order.ProductionModel, revisionId, revisionId)
            : null;

    internal static object DefinitionRevisionIds(
        string productionModel,
        Guid revisionId,
        Guid? routingRevisionId) =>
        string.Equals(productionModel, ProductionModels.Discrete, StringComparison.Ordinal)
            ? new DiscreteDefinitionRevisionIdsView(revisionId, routingRevisionId ?? revisionId)
            : new FormulaDefinitionRevisionIdsView(revisionId);

    internal static object ProductionOrderDefinitionRevisionIds(ProductionOrder order) =>
        DefinitionRevisionIds(
            order.ProductionModel,
            order.DefinitionRevisionId,
            order.RoutingRevisionId ?? order.DefinitionRevisionId);
}
