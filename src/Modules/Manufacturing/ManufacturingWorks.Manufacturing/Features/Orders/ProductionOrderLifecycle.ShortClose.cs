using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal sealed record ShortCloseProductionOrderRequest(string Reason);

internal static partial class ProductionOrderLifecycle
{
    internal static async Task<IResult> ShortClose(
        Guid productionOrderId,
        ShortCloseProductionOrderRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
        IStockAvailabilityReader availability,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        IHttpContextAccessor httpContextAccessor,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ManufacturingRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderComplete, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        var reason = Format.Text(body.Reason, "reason", 500, true);

        if (order.Status == ProductionOrderStatuses.Completed)
        {
            context.SetVersionHeader(order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        if (order.Status != ProductionOrderStatuses.InProgress)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be short-closed.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var executed = await ProductionOrderQueries.HasExecutedFactsAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);

        if (!executed)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                "A production order with no consumption, output, or production reports cannot be short-closed; use cancel instead.",
                new Dictionary<string, string> { ["productionOrderId"] = order.Id.ToString() });
        }

        var reversedReportIds = database.ProductionReportReversals
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == order.Id)
            .Select(x => x.OriginalReportId);
        var outputs = await database.ProductionReportOutputs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ProductionOrderId == order.Id
                && !reversedReportIds.Contains(x.ReportId))
            .ToListAsync(cancellationToken);
        var outputKeys = outputs
            .Select(x => (x.ItemId, x.LotId, x.SerialId))
            .Distinct()
            .ToList();

        if (outputKeys.Count == 0 && order.OutputLotId is { } outputLotId)
        {
            outputKeys.Add((order.OutputItemId, (Guid?)outputLotId, (Guid?)null));
        }

        if (outputKeys.Count > 0)
        {
            var keySet = outputKeys.ToHashSet();
            var itemIds = outputKeys.Select(x => x.ItemId).Distinct().ToList();
            var heldRows = await availability.GetMany(order.LegalEntityId, itemIds, cancellationToken);
            var (qualityHeld, blocked) = ProductionOrderValidation.SumHeldAndBlocked(
                heldRows,
                x => keySet.Contains((x.ItemId, x.LotId, x.SerialId)));

            ProductionOrderValidation.EnsureNotHeldOrBlocked(qualityHeld, blocked);
        }

        var activeReservations = await reservations.GetActiveByDemand(
            order.TenantId,
            ProductionStockResolution.OrderDemand(order),
            cancellationToken);
        var releasedReservationIds = new List<Guid>(activeReservations.Count);

        foreach (var reservation in activeReservations
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.ReservationId))
        {
            await reservations.Release(reservation.ReservationId, cancellationToken);
            releasedReservationIds.Add(reservation.ReservationId);
        }

        var operations = await ProductionOrderQueries.LockOperationsAsync(database, tenantId, order.Id, cancellationToken);

        foreach (var operation in operations.Where(x => !string.Equals(x.Status, OperationStatuses.Completed, StringComparison.Ordinal)))
        {
            database.Entry(operation).CurrentValues.SetValues(operation with
            {
                Status = OperationStatuses.Completed,
                CompletedAt = now
            });
        }

        var yield = order.PlannedQuantity > 0m
            ? Math.Round(order.OutputQuantity / order.PlannedQuantity, 4, MidpointRounding.AwayFromZero)
            : 0m;

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.Completed,
            Yield = yield,
            CompletedAt = now,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "ProductionOrderShortClosed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    orderNumber = order.OrderNumber,
                    legalEntityId = order.LegalEntityId,
                    outputItemId = order.OutputItemId,
                    reason,
                    releasedReservationIds,
                    plannedQuantity = order.PlannedQuantity,
                    outputQuantity = order.OutputQuantity,
                    scrapQuantity = order.ScrapQuantity,
                    lossQuantity = order.LossQuantity,
                    uom = order.Uom,
                    yield,
                    version = updated.Version
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        await auditTrail.Append(
            new AuditEntry(
                "short_closed",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    reason,
                    yield,
                    releasedReservations = releasedReservationIds.Count
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }
}
