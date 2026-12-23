using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static class WorkCenterCapacityEndpoints
{
    private const int MaximumDays = 366;

    internal static async Task<IResult> Get(
        Guid workCenterId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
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

        var entity = await legalEntities.Get(workCenter.LegalEntityId, cancellationToken);
        var today = Format.BusinessDate(entity.TimeZone, DateTimeOffset.UtcNow);
        var fromDate = from ?? today;
        var toDate = to ?? fromDate.AddDays(29);

        if (toDate < fromDate || toDate.DayNumber - fromDate.DayNumber + 1 > MaximumDays)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"The date range must be forward and at most {MaximumDays} days.",
                new Dictionary<string, string> { ["to"] = $"Within {MaximumDays} days of from." });
        }

        var weekly = await WeeklyAsync(database, tenantId, workCenterId, cancellationToken);
        var exceptions = await ExceptionsAsync(database, tenantId, workCenterId, cancellationToken);

        var orders = await database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == workCenter.LegalEntityId
                && x.Status != ProductionOrderStatuses.Cancelled
                && x.Status != ProductionOrderStatuses.Closed
                && x.PlannedStart >= fromDate
                && x.PlannedStart <= toDate)
            .ToListAsync(cancellationToken);

        var orderIds = orders.Select(x => x.Id).ToList();
        var operations = orderIds.Count == 0
            ? []
            : await database.ProductionOrderOperations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && orderIds.Contains(x.ProductionOrderId)
                    && x.WorkCenterId == workCenterId)
                .ToListAsync(cancellationToken);
        var operationsByOrder = operations
            .GroupBy(x => x.ProductionOrderId)
            .ToDictionary(x => x.Key, x => x.ToList());

        var unmaterialized = orders
            .Where(order => !operationsByOrder.ContainsKey(order.Id) && order.DefinitionSnapshot is null)
            .ToList();
        var revisionIds = unmaterialized
            .Select(order => order.RoutingRevisionId ?? order.DefinitionRevisionId)
            .Distinct()
            .ToList();
        var routingOperations = revisionIds.Count == 0
            ? []
            : await database.RoutingOperations
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && revisionIds.Contains(x.RevisionId)
                    && x.WorkCenterId == workCenterId)
                .ToListAsync(cancellationToken);
        var routingByRevision = routingOperations
            .GroupBy(x => x.RevisionId)
            .ToDictionary(x => x.Key, x => x.ToList());

        var loadByDate = new Dictionary<DateOnly, decimal>();
        var orderCountByDate = new Dictionary<DateOnly, int>();

        foreach (var order in orders)
        {
            var minutes = 0m;

            if (operationsByOrder.TryGetValue(order.Id, out var materialized))
            {
                foreach (var operation in materialized)
                {
                    var remaining = Amounts.RoundQuantity(
                        Math.Max(0m, operation.PlannedQuantity - operation.CompletedQuantity - operation.RejectedQuantity));
                    var started = operation.StartedAt is not null
                        || operation.StartedQuantity > 0m
                        || !string.Equals(operation.Status, OperationStatuses.Pending, StringComparison.Ordinal);
                    minutes += started
                        ? Amounts.RoundQuantity(remaining * operation.RunTimeMinutesPerUnit)
                        : CapacityCalculator.RequiredMinutes(operation.SetupMinutes, operation.RunTimeMinutesPerUnit, remaining);
                }
            }
            else if (order.DefinitionSnapshot is not null)
            {
                var snapshot = ProductionDefinitionSnapshots.Parse(order.DefinitionSnapshot);
                var selected = snapshot.Operations
                    .Where(operation => operation.WorkCenterId == workCenterId)
                    .Where(operation => order.ReworkOperationSequences is not { Length: > 0 }
                        || order.ReworkOperationSequences.Contains(operation.Sequence));
                var remaining = Amounts.RoundQuantity(Math.Max(0m, order.PlannedQuantity - order.OutputQuantity));

                foreach (var operation in selected)
                {
                    minutes += CapacityCalculator.RequiredMinutes(
                        operation.SetupMinutes,
                        operation.RunTimeMinutesPerUnit,
                        remaining);
                }
            }
            else
            {
                var revisionId = order.RoutingRevisionId ?? order.DefinitionRevisionId;
                var selected = routingByRevision.GetValueOrDefault(revisionId, [])
                    .Where(operation => order.ReworkOperationSequences is not { Length: > 0 }
                        || order.ReworkOperationSequences.Contains(operation.Sequence));
                var remaining = Amounts.RoundQuantity(Math.Max(0m, order.PlannedQuantity - order.OutputQuantity));

                foreach (var operation in selected)
                {
                    minutes += CapacityCalculator.RequiredMinutes(
                        operation.SetupMinutes,
                        operation.RunTimeMinutesPerUnit,
                        remaining);
                }
            }

            minutes = Amounts.RoundQuantity(minutes);

            if (minutes <= 0m)
            {
                continue;
            }

            loadByDate[order.PlannedStart] = Amounts.RoundQuantity(loadByDate.GetValueOrDefault(order.PlannedStart) + minutes);
            orderCountByDate[order.PlannedStart] = orderCountByDate.GetValueOrDefault(order.PlannedStart) + 1;
        }

        var capacities = new List<WorkCenterCapacityDayView>();
        var loads = new List<WorkCenterLoadDayView>();
        var overloadedAny = false;

        for (var date = fromDate; date <= toDate; date = date.AddDays(1))
        {
            var (capacity, source) = CapacityCalculator.AvailableOn(date, weekly, exceptions);
            var load = loadByDate.GetValueOrDefault(date);
            var overloaded = load > capacity;

            capacities.Add(new WorkCenterCapacityDayView(date, capacity, source));
            loads.Add(new WorkCenterLoadDayView(
                date,
                load,
                orderCountByDate.GetValueOrDefault(date),
                overloaded));
            overloadedAny |= overloaded;
        }

        return Results.Ok(new WorkCenterCapacityView(
            workCenter.Id,
            workCenter.Code,
            workCenter.Name,
            workCenter.LegalEntityId,
            fromDate,
            toDate,
            capacities,
            loads,
            overloadedAny));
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
