using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static class MaterialPlanQueries
{
    internal static Task<MaterialPlan?> FindAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken) =>
        database.MaterialPlans
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == planId, cancellationToken);

    internal static Task<List<MaterialPlanLine>> LinesAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken) =>
        database.MaterialPlanLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PlanId == planId)
            .OrderBy(x => x.BucketStart)
            .ThenBy(x => x.ItemId)
            .ToListAsync(cancellationToken);

    internal static int BucketCount(DateOnly horizonStart, DateOnly horizonEnd)
    {
        var first = FirstBucketStart(horizonStart);
        var count = 0;

        for (var start = first; start <= horizonEnd; start = start.AddDays(7))
        {
            count++;
        }

        return count == 0 ? 1 : count;
    }

    internal static DateOnly FirstBucketStart(DateOnly date)
    {
        var offset = ((int)DayOfWeek.Monday - (int)date.DayOfWeek + 7) % 7;
        return date.AddDays(offset);
    }

    internal static MaterialPlanView View(
        MaterialPlan plan,
        IEnumerable<MaterialPlanLine> lines,
        IEnumerable<PlannedOrder>? plannedOrders = null) => new(
        plan.Id,
        plan.LegalEntityId,
        plan.RunKey,
        plan.HorizonStart,
        plan.HorizonEnd,
        BucketCount(plan.HorizonStart, plan.HorizonEnd),
        plan.Status,
        plan.PlannedOrderCount,
        plan.PurchaseSuggestionCount,
        plan.PurchaseSuggestionStatus,
        plan.PurchaseSuggestionFailureCode,
        plan.PurchaseSuggestionFailureMessage,
        plan.WarningCodes,
        plan.StartedAt,
        plan.CompletedAt,
        (plannedOrders ?? [])
            .OrderBy(x => x.NeedDate)
            .ThenBy(x => x.ItemId)
            .Select(PlannedOrderQueries.View)
            .ToList(),
        lines
            .OrderBy(x => x.BucketStart)
            .ThenBy(x => x.ItemId)
            .Select(line => new MaterialPlanLineView(
                line.Id,
                line.ItemId,
                line.BucketStart,
                line.BucketEnd,
                Format.Quantity(line.DemandQuantity, line.Uom),
                Format.Quantity(line.SupplyQuantity, line.Uom),
                Format.Quantity(line.NetRequirement, line.Uom),
                line.Action,
                line.ProductionOrderId,
                line.PlannedOrderId,
                line.SourceReference,
                line.DemandPegs,
                line.SupplyPegs,
                line.NeedDate))
            .ToList());

    internal static async Task<MaterialPlanView> ViewAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken)
    {
        var plan = await FindAsync(database, tenantId, planId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No material plan matches the identifier.");

        var lines = await LinesAsync(database, tenantId, planId, cancellationToken);
        var plannedOrders = await PlannedOrderQueries.ListAsync(database, tenantId, planId, cancellationToken);
        return View(plan, lines, plannedOrders);
    }
}
