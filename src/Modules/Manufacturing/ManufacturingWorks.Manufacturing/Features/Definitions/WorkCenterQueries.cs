using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static class WorkCenterQueries
{
    internal static Task<WorkCenter?> FindAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid workCenterId,
        CancellationToken cancellationToken) =>
        database.WorkCenters
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == workCenterId, cancellationToken);

    internal static async Task<WorkCenter?> LockAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid workCenterId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.work_centers
            WHERE tenant_id = {tenantId} AND id = {workCenterId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.WorkCenters
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == workCenterId, cancellationToken);
    }

    internal static Task<List<WorkCenterRate>> RatesAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> workCenterIds,
        CancellationToken cancellationToken) =>
        workCenterIds.Count == 0
            ? Task.FromResult(new List<WorkCenterRate>())
            : database.WorkCenterRates
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && workCenterIds.Contains(x.WorkCenterId))
                .OrderBy(x => x.EffectiveFrom)
                .ToListAsync(cancellationToken);

    internal static async Task<WorkCenterRate> RateForAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid workCenterId,
        DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        var rate = await database.WorkCenterRates
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.WorkCenterId == workCenterId
                && x.EffectiveFrom <= businessDate
                && (x.EffectiveTo == null || x.EffectiveTo >= businessDate))
            .OrderByDescending(x => x.EffectiveFrom)
            .FirstOrDefaultAsync(cancellationToken);

        return rate ?? throw new Rejection(
            RejectionCodes.MANUFACTURING_RATE_MISSING,
            "No work-center rate covers the report's business date.",
            new Dictionary<string, string> { ["workCenterId"] = workCenterId.ToString(), ["date"] = businessDate.ToString("yyyy-MM-dd") });
    }

    internal static WorkCenterView View(WorkCenter workCenter, IEnumerable<WorkCenterRate> rates) => new(
        workCenter.Id,
        workCenter.Version,
        workCenter.LegalEntityId,
        workCenter.FacilityId,
        workCenter.Code,
        workCenter.Name,
        workCenter.Status,
        workCenter.CreatedAt,
        workCenter.UpdatedAt,
        rates
            .OrderBy(x => x.EffectiveFrom)
            .Select(RateView)
            .ToList());

    internal static WorkCenterRateView RateView(WorkCenterRate rate) => new(
        rate.Id,
        rate.WorkCenterId,
        Format.Money(rate.LaborRatePerHour, rate.Currency),
        Format.Money(rate.MachineRatePerHour, rate.Currency),
        rate.OverheadPercentage.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
        rate.EffectiveFrom,
        rate.EffectiveTo);
}
