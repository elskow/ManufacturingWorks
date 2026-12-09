using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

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
            "MANUFACTURING_RATE_MISSING",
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
        ManufacturingFormat.Money(rate.LaborRatePerHour, rate.Currency),
        ManufacturingFormat.Money(rate.MachineRatePerHour, rate.Currency),
        rate.OverheadPercentage.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
        rate.EffectiveFrom,
        rate.EffectiveTo);
}

internal static class WorkCentersEndpoints
{
    internal static async Task<IResult> Create(
        CreateWorkCenterRequest body,
        ManufacturingDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.DefinitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty || body.FacilityId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A legal entity and a facility are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["facilityId"] = "Required.",
                });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);

        var code = ManufacturingFormat.Text(body.Code, "code", 32, true).ToUpperInvariant();
        var name = ManufacturingFormat.Text(body.Name, "name", 128, true);

        var exists = await database.WorkCenters
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == body.LegalEntityId && x.Code == code,
                cancellationToken);

        if (exists)
        {
            throw new Rejection(
                "MANUFACTURING_WORK_CENTER_CODE_DUPLICATE",
                $"Work-center code {code} is already in use for the legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var workCenter = new WorkCenter
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            LegalEntityId = body.LegalEntityId,
            FacilityId = body.FacilityId,
            Code = code,
            Name = name,
            Status = DefinitionStatuses.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.WorkCenters.Add(workCenter);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry("created", "WorkCenter", workCenter.Id, workCenter.LegalEntityId, null, new
            {
                workCenter.Code,
                workCenter.FacilityId,
            }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{workCenter.Version}\"";
        return Results.Created(
            $"/api/v1/work-centers/{workCenter.Id}",
            WorkCenterQueries.View(workCenter, []));
    }

    internal static async Task<IResult> List(
        ManufacturingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? facilityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = ManufacturingRequest.Limit(request);
        var cursor = ManufacturingRequest.Cursor(request);

        var query = database.WorkCenters
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (facilityId is { } facility)
        {
            query = query.Where(x => x.FacilityId == facility);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await ManufacturingPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var rates = await WorkCenterQueries.RatesAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var byWorkCenter = rates
            .GroupBy(x => x.WorkCenterId)
            .ToDictionary(x => x.Key, x => x.ToList());

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? ManufacturingRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<WorkCenterView>(
            rows.Select(x => WorkCenterQueries.View(x, byWorkCenter.GetValueOrDefault(x.Id, []))).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid workCenterId,
        ManufacturingDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var workCenter = await WorkCenterQueries.FindAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No work center matches the identifier.");

        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);

        context.Response.Headers.ETag = $"\"{workCenter.Version}\"";
        return Results.Ok(WorkCenterQueries.View(workCenter, rates));
    }

    internal static async Task<IResult> AddRate(
        Guid workCenterId,
        CreateWorkCenterRateRequest body,
        ManufacturingDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ManufacturingPermissions.DefinitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var labor = ManufacturingFormat.ParseMoney(body.LaborRatePerHour, "laborRatePerHour");
        var machine = ManufacturingFormat.ParseMoney(body.MachineRatePerHour, "machineRatePerHour");

        if (!string.Equals(labor.Currency, machine.Currency, StringComparison.Ordinal))
        {
            throw new Rejection(
                "ACCOUNTING_CURRENCY_UNSUPPORTED",
                "The labor and machine rates must share one currency.",
                new Dictionary<string, string> { ["machineRatePerHour.currency"] = labor.Currency });
        }

        var overhead = ManufacturingFormat.ParsePercentage(body.OverheadPercentage, "overheadPercentage", 0m, 100m);
        var effectiveFrom = ManufacturingFormat.EnsureDate(body.EffectiveFrom, "effectiveFrom");
        var effectiveTo = body.EffectiveTo;

        if (effectiveTo is { } end && end < effectiveFrom)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "effectiveTo may not precede effectiveFrom.",
                new Dictionary<string, string> { ["effectiveTo"] = "On or after effectiveFrom." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var workCenter = await WorkCenterQueries.LockAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No work center matches the identifier.");

        ManufacturingRequest.RequireVersion(request, workCenter.Version);

        var entity = await legalEntities.Get(workCenter.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureCurrency(labor.Currency, entity.BaseCurrency, "laborRatePerHour.currency");

        var existing = await database.WorkCenterRates
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id)
            .ToListAsync(cancellationToken);

        var overlaps = existing.Any(rate =>
            effectiveFrom <= (rate.EffectiveTo ?? DateOnly.MaxValue)
            && (effectiveTo ?? DateOnly.MaxValue) >= rate.EffectiveFrom);

        if (overlaps)
        {
            throw new Rejection(
                "MANUFACTURING_RATE_PERIOD_CONFLICT",
                "An effective rate already covers part of the requested period.",
                new Dictionary<string, string> { ["effectiveFrom"] = effectiveFrom.ToString("yyyy-MM-dd") });
        }

        var created = new WorkCenterRate
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            WorkCenterId = workCenter.Id,
            LaborRatePerHour = labor.Amount,
            MachineRatePerHour = machine.Amount,
            OverheadPercentage = overhead,
            Currency = entity.BaseCurrency,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo,
            CreatedAt = now,
        };

        database.WorkCenterRates.Add(created);

        var updated = workCenter with
        {
            Version = workCenter.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(workCenter).CurrentValues.SetValues(updated);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ManufacturingAudit.AppendAsync(
            services,
            new AuditEntry(
                "rate_added",
                "WorkCenter",
                workCenter.Id,
                workCenter.LegalEntityId,
                null,
                new { created.LaborRatePerHour, created.MachineRatePerHour, created.OverheadPercentage, created.EffectiveFrom }),
            cancellationToken);

        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(WorkCenterQueries.View(updated, rates));
    }
}
