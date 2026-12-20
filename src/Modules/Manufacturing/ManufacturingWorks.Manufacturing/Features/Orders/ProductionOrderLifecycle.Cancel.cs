using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionOrderLifecycle
{
    internal static async Task<IResult> Cancel(
        Guid productionOrderId,
        CancelProductionOrderRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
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

        var reason = Format.Text(body.Reason, "reason", 500, true);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await ProductionOrderQueries.LockAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.OrderCancel, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status == ProductionOrderStatuses.Cancelled)
        {
            context.SetVersionHeader(order.Version);
            return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
        }

        var executed = await ProductionOrderQueries.HasExecutedFactsAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);

        if (executed)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_CANCELLATION_NOT_PERMITTED,
                "A production order cannot be cancelled after consumption or output.",
                new Dictionary<string, string> { ["productionOrderId"] = order.Id.ToString() });
        }

        if (order.Status is ProductionOrderStatuses.Completed or ProductionOrderStatuses.Closed)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ORDER_STATE_INVALID,
                $"A production order in {order.Status} cannot be cancelled.",
                new Dictionary<string, string> { ["status"] = order.Status });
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

        var updated = order with
        {
            Version = order.Version + 1,
            Status = ProductionOrderStatuses.Cancelled,
            CancellationReason = reason,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "ProductionOrderCancelled",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    productionOrderId = order.Id,
                    orderNumber = order.OrderNumber,
                    legalEntityId = order.LegalEntityId,
                    cancellationReason = reason,
                    releasedReservationIds,
                    version = updated.Version,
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
                "cancelled",
                "ProductionOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    reason,
                    releasedReservations = releasedReservationIds.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await ProductionOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
