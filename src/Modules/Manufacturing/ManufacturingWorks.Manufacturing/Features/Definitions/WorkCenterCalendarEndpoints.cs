using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal sealed record WorkCenterCalendarDayRequest(int DayOfWeek, decimal CapacityMinutes);

internal sealed record WorkCenterCalendarExceptionRequest(DateOnly Date, decimal CapacityMinutes, string? Note);

internal sealed record WorkCenterCalendarPutRequest(
    IReadOnlyList<WorkCenterCalendarDayRequest>? Days,
    IReadOnlyList<WorkCenterCalendarExceptionRequest>? Exceptions);

internal static class WorkCenterCalendarEndpoints
{
    private const decimal MaximumDailyMinutes = 10080m;

    internal static async Task<IResult> Put(
        Guid workCenterId,
        WorkCenterCalendarPutRequest request,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A calendar requires weekly days and date exceptions.");
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var workCenter = await database.WorkCenters
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, workCenter.LegalEntityId, cancellationToken);

        var days = new Dictionary<int, decimal>();

        foreach (var day in request.Days ?? [])
        {
            if (day.DayOfWeek is < 1 or > 7)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "dayOfWeek is 1 (Monday) through 7 (Sunday).",
                    new Dictionary<string, string> { ["days.dayOfWeek"] = "1 to 7." });
            }

            EnsureCapacity(day.CapacityMinutes, "days.capacityMinutes");

            if (!days.TryAdd(day.DayOfWeek, day.CapacityMinutes))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Each weekday appears once in a calendar.",
                    new Dictionary<string, string> { ["days.dayOfWeek"] = day.DayOfWeek.ToString() });
            }
        }

        var exceptions = new Dictionary<DateOnly, WorkCenterCalendarExceptionRequest>();

        foreach (var exception in request.Exceptions ?? [])
        {
            EnsureCapacity(exception.CapacityMinutes, "exceptions.capacityMinutes");

            if (!exceptions.TryAdd(exception.Date, exception))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Each exception date appears once in a calendar.",
                    new Dictionary<string, string> { ["exceptions.date"] = exception.Date.ToString("yyyy-MM-dd") });
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var existingDays = await database.WorkCenterCalendarDays
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId)
            .ToListAsync(cancellationToken);
        var existingExceptions = await database.WorkCenterCalendarExceptions
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId)
            .ToListAsync(cancellationToken);
        database.WorkCenterCalendarDays.RemoveRange(existingDays);
        database.WorkCenterCalendarExceptions.RemoveRange(existingExceptions);

        foreach (var (dayOfWeek, minutes) in days.OrderBy(x => x.Key))
        {
            database.WorkCenterCalendarDays.Add(new WorkCenterCalendarDay
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                WorkCenterId = workCenterId,
                DayOfWeek = dayOfWeek,
                CapacityMinutes = minutes,
                Version = 1,
            });
        }

        foreach (var exception in exceptions.Values.OrderBy(x => x.Date))
        {
            database.WorkCenterCalendarExceptions.Add(new WorkCenterCalendarException
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                WorkCenterId = workCenterId,
                Date = exception.Date,
                CapacityMinutes = exception.CapacityMinutes,
                Note = string.IsNullOrWhiteSpace(exception.Note) ? null : exception.Note.Trim(),
                Version = 1,
            });
        }

        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "workcenter.calendar.update",
                "WorkCenter",
                workCenterId,
                workCenter.LegalEntityId,
                null,
                new
                {
                    dayCount = days.Count,
                    exceptionCount = exceptions.Count,
                }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(new WorkCenterCalendarView(
            workCenterId,
            days.OrderBy(x => x.Key).Select(x => new WorkCenterCalendarDayView(x.Key, x.Value)).ToList(),
            exceptions.Values
                .OrderBy(x => x.Date)
                .Select(x => new WorkCenterCalendarExceptionView(
                    x.Date,
                    x.CapacityMinutes,
                    string.IsNullOrWhiteSpace(x.Note) ? null : x.Note.Trim()))
                .ToList()));
    }

    internal static async Task<IResult> Get(
        Guid workCenterId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var workCenter = await database.WorkCenters
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.Read, workCenter.LegalEntityId, cancellationToken);

        var (fromDate, toDate) = Range(from, to, 366);
        var weekly = await WeeklyAsync(database, tenantId, workCenterId, cancellationToken);
        var exceptionRows = await database.WorkCenterCalendarExceptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId)
            .OrderBy(x => x.Date)
            .ToListAsync(cancellationToken);
        var exceptions = exceptionRows.ToDictionary(x => x.Date, x => x.CapacityMinutes);

        return Results.Ok(new WorkCenterCalendarRangeView(
            workCenterId,
            Dates(fromDate, toDate).Select(date =>
            {
                var (minutes, source) = CapacityCalculator.AvailableOn(date, weekly, exceptions);
                return new WorkCenterCalendarDateView(date, CapacityCalculator.IsoDayOfWeek(date), minutes, source);
            }).ToList(),
            weekly.OrderBy(x => x.Key).Select(x => new WorkCenterCalendarDayView(x.Key, x.Value)).ToList(),
            exceptionRows.Select(x => new WorkCenterCalendarExceptionView(x.Date, x.CapacityMinutes, x.Note)).ToList()));
    }

    internal static async Task<IResult> Capacity(
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(ManufacturingPermissions.Read, entityId, cancellationToken);

        var (fromDate, toDate) = Range(from, to, 92);
        var workCenters = await database.WorkCenters
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entityId)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);
        var workCenterIds = workCenters.Select(x => x.Id).ToList();

        var weeklyByCenter = new Dictionary<Guid, Dictionary<int, decimal>>();
        var exceptionsByCenter = new Dictionary<Guid, Dictionary<DateOnly, decimal>>();

        foreach (var workCenterId in workCenterIds)
        {
            weeklyByCenter[workCenterId] = await WeeklyAsync(database, tenantId, workCenterId, cancellationToken);
            exceptionsByCenter[workCenterId] = await ExceptionsAsync(database, tenantId, workCenterId, cancellationToken);
        }

        var operations = await database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == entityId
                && (x.Status == ProductionOrderStatuses.Released
                    || x.Status == ProductionOrderStatuses.InProgress
                    || x.Status == ProductionOrderStatuses.OnHold)
                && x.PlannedStart >= fromDate
                && x.PlannedStart <= toDate)
            .SelectMany(
                order => database.ProductionOrderOperations
                    .Where(operation => operation.ProductionOrderId == order.Id && workCenterIds.Contains(operation.WorkCenterId))
                    .Select(operation => new
                    {
                        operation.WorkCenterId,
                        order.PlannedStart,
                        operation.SetupMinutes,
                        operation.RunTimeMinutesPerUnit,
                        operation.PlannedQuantity,
                    }))
            .ToListAsync(cancellationToken);

        var plannedByKey = operations
            .GroupBy(x => (x.WorkCenterId, x.PlannedStart))
            .ToDictionary(
                group => group.Key,
                group => Amounts.RoundQuantity(group.Sum(x => CapacityCalculator.RequiredMinutes(x.SetupMinutes, x.RunTimeMinutesPerUnit, x.PlannedQuantity))));

        var reports = workCenterIds.Count == 0
            ? []
            : await database.ProductionReports
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.WorkCenterId != null
                    && workCenterIds.Contains(x.WorkCenterId.Value)
                    && x.ReportedAt >= new DateTimeOffset(fromDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
                    && x.ReportedAt < new DateTimeOffset(toDate.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))
                .Select(x => new
                {
                    WorkCenterId = x.WorkCenterId!.Value,
                    Date = DateOnly.FromDateTime(x.ReportedAt.UtcDateTime),
                    x.LaborMinutes,
                    x.MachineMinutes,
                })
                .ToListAsync(cancellationToken);

        var laborByKey = reports
            .GroupBy(x => (x.WorkCenterId, x.Date))
            .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => x.LaborMinutes ?? 0m)));
        var machineByKey = reports
            .GroupBy(x => (x.WorkCenterId, x.Date))
            .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => x.MachineMinutes ?? 0m)));

        var rows = new List<CapacityRowView>();

        foreach (var workCenter in workCenters)
        {
            foreach (var date in Dates(fromDate, toDate))
            {
                var (available, _) = CapacityCalculator.AvailableOn(date, weeklyByCenter[workCenter.Id], exceptionsByCenter[workCenter.Id]);
                var planned = plannedByKey.GetValueOrDefault((workCenter.Id, date));
                rows.Add(new CapacityRowView(
                    workCenter.Id,
                    workCenter.Code,
                    date,
                    available,
                    planned,
                    laborByKey.GetValueOrDefault((workCenter.Id, date)),
                    machineByKey.GetValueOrDefault((workCenter.Id, date)),
                    CapacityCalculator.UtilizationPercent(planned, available),
                    planned > available));
            }
        }

        return Results.Ok(new CapacityReportView(entityId, fromDate, toDate, rows));
    }

    private static void EnsureCapacity(decimal minutes, string field)
    {
        if (minutes < 0 || minutes > MaximumDailyMinutes)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Capacity minutes are between zero and a week of minutes.",
                new Dictionary<string, string> { [field] = "0 to 10080." });
        }
    }

    private static (DateOnly From, DateOnly To) Range(DateOnly? from, DateOnly? to, int maximumDays)
    {
        var fromDate = from ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var toDate = to ?? fromDate.AddDays(30);

        if (toDate < fromDate || toDate.DayNumber - fromDate.DayNumber + 1 > maximumDays)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"The date range must be forward and at most {maximumDays} days.",
                new Dictionary<string, string> { ["to"] = $"Within {maximumDays} days of from." });
        }

        return (fromDate, toDate);
    }

    private static IEnumerable<DateOnly> Dates(DateOnly from, DateOnly to)
    {
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            yield return date;
        }
    }

    private static async Task<Dictionary<int, decimal>> WeeklyAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid workCenterId,
        CancellationToken cancellationToken) =>
        await database.WorkCenterCalendarDays
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId)
            .ToDictionaryAsync(x => x.DayOfWeek, x => x.CapacityMinutes, cancellationToken);

    private static async Task<Dictionary<DateOnly, decimal>> ExceptionsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid workCenterId,
        CancellationToken cancellationToken) =>
        await database.WorkCenterCalendarExceptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId)
            .ToDictionaryAsync(x => x.Date, x => x.CapacityMinutes, cancellationToken);
}
