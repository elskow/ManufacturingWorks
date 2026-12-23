using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class DeliveryRequestsEndpoints
{
    internal static Task<IResult> Cancel(
        Guid deliveryRequestId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken) =>
        CancelCore(
            deliveryRequestId,
            database,
            scopeAuthorizer,
            reservations,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            context,
            cancellationToken);

    internal static Task<IResult> CancelByDeliveryRequest(
        Guid deliveryRequestId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken) =>
        CancelCore(
            deliveryRequestId,
            database,
            scopeAuthorizer,
            reservations,
            auditTrail,
            httpContextAccessor,
            principal,
            request,
            context,
            cancellationToken);

    private static async Task<IResult> CancelCore(
        Guid deliveryRequestId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockReservations reservations,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var body = await SalesRequest.OptionalBodyAsync<CancelDeliveryRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var delivery = await DeliveryRequestQueries.LockAsync(database, tenantId, deliveryRequestId, cancellationToken);

        await scopeAuthorizer.DemandWarehouse(
            SalesPermissions.DeliveryManage,
            delivery.WarehouseId,
            cancellationToken);

        request.RequireVersion(delivery.Version);

        if (delivery.Status == DeliveryRequestStatuses.Cancelled)
        {
            await transaction.RollbackAsync(cancellationToken);
            var cancelledLines = await DeliveryRequestQueries.LinesAsync(
                database,
                tenantId,
                deliveryRequestId,
                cancellationToken);
            var cancelledProgress = await DeliveryFulfillmentQueries.ProgressAsync(
                database,
                tenantId,
                [deliveryRequestId],
                cancellationToken);
            context.SetVersionHeader(delivery.Version);
            return Results.Ok(DeliveryRequestQueries.View(
                delivery,
                cancelledLines,
                cancelledProgress.GetValueOrDefault(deliveryRequestId)));
        }

        if (DeliveryRequestStatuses.IsIssued(delivery.Status) || delivery.StockPostingId is not null)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_POSTED,
                "A posted delivery cannot be cancelled; use a sales return.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        if (delivery.Status != DeliveryRequestStatuses.Open)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                $"A delivery request in {delivery.Status} cannot be cancelled.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var deliveryLines = await DeliveryRequestQueries.LockLinesAsync(
            database,
            tenantId,
            deliveryRequestId,
            cancellationToken);
        var order = await SalesOrderQueries.LockAsync(
            database,
            tenantId,
            delivery.SalesOrderId,
            cancellationToken);
        var orderLines = await SalesOrderQueries.LockLinesAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);
        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            orderLines,
            cancellationToken);
        var activeReservations = projection.Active;
        var remainingByReservation = activeReservations.ToDictionary(
            entry => entry.Key,
            entry => Amounts.RoundQuantity(entry.Value.RemainingQuantity));
        var rowsByLine = projection.Rows
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList());
        var released = 0;

        foreach (var deliveryLine in deliveryLines.OrderBy(x => x.LineNumber))
        {
            var need = Amounts.RoundQuantity(deliveryLine.RequestedQuantity);

            if (need <= 0)
            {
                continue;
            }

            var candidates = rowsByLine.GetValueOrDefault(deliveryLine.SalesOrderLineId, [])
                .Select(row => activeReservations.GetValueOrDefault(row.ReservationId))
                .Where(reservation => reservation is not null
                    && reservation.ItemId == deliveryLine.ItemId
                    && reservation.WarehouseId == delivery.WarehouseId
                    && reservation.StorageLocationId == deliveryLine.StorageLocationId
                    && reservation.LotId == deliveryLine.LotId
                    && reservation.SerialId == deliveryLine.SerialId)
                .Select(reservation => reservation!)
                .ToList();

            foreach (var reservation in candidates)
            {
                if (need <= 0)
                {
                    break;
                }

                var remaining = remainingByReservation.GetValueOrDefault(reservation.ReservationId);
                var take = Math.Min(need, remaining);

                if (take <= 0)
                {
                    continue;
                }

                var releaseKey = $"delivery-cancel:{delivery.Id:N}:{deliveryLine.Id:N}:{reservation.ReservationId:N}";
                await reservations.ReleaseQuantity(
                    reservation.ReservationId,
                    take,
                    deliveryLine.Uom,
                    releaseKey,
                    cancellationToken);
                remainingByReservation[reservation.ReservationId] = Amounts.RoundQuantity(remaining - take);
                need = Amounts.RoundQuantity(need - take);
                released++;
            }
        }

        var refreshed = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            projection.Lines,
            cancellationToken);
        var updatedOrder = order with
        {
            Version = order.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        var reason = Format.Text(body?.Reason, "reason", 500, false);
        var updated = delivery with
        {
            Status = DeliveryRequestStatuses.Cancelled,
            CancelledAt = now,
            CancellationReason = reason.Length == 0 ? null : reason,
            Version = delivery.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(delivery).CurrentValues.SetValues(updated);

        var activePickTasks = await database.PickTasks
            .Where(x => x.TenantId == tenantId
                && x.DeliveryRequestId == deliveryRequestId
                && (x.Status == PickTaskStatuses.Open || x.Status == PickTaskStatuses.InProgress))
            .ToListAsync(cancellationToken);

        foreach (var pickTask in activePickTasks)
        {
            database.Entry(pickTask).CurrentValues.SetValues(pickTask with
            {
                Status = PickTaskStatuses.Cancelled,
                Version = pickTask.Version + 1,
            });
        }

        var correlationId = SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var cancelledShipments = await ShipmentWorkflow.CancelPlannedForDeliveryAsync(
            database,
            tenantId,
            delivery,
            session.UserId,
            updated.CancellationReason,
            now,
            correlationId,
            cancellationToken);
        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "DeliveryCancelled",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    orderNumber = order.DocumentNumber,
                    delivery.LegalEntityId,
                    order.CustomerId,
                    delivery.WarehouseId,
                    reason = updated.CancellationReason,
                    actorUserId = session.UserId,
                    cancelledAt = now,
                    releasedReservations = released,
                    cancelledShipments = cancelledShipments.Select(x => new
                    {
                        shipmentId = x.Id,
                        shipmentNumber = x.ShipmentNumber,
                        x.Carrier,
                        x.TrackingNumber,
                        x.Version,
                    }),
                    lines = deliveryLines.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.ItemId,
                        quantity = x.RequestedQuantity,
                        x.Uom,
                        x.LotId,
                        x.SerialId,
                        x.StorageLocationId,
                    }),
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "DeliveryRequest",
                delivery.Id,
                delivery.LegalEntityId,
                new { status = delivery.Status, delivery.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    reason = updated.CancellationReason,
                    releasedReservations = released,
                    cancelledShipments = cancelledShipments.Count,
                }),
            cancellationToken);

        foreach (var shipment in cancelledShipments)
        {
            await auditTrail.Append(
                new AuditEntry(
                    "cancelled",
                    "Shipment",
                    shipment.Id,
                    shipment.LegalEntityId,
                    new { status = ShipmentStatuses.Planned, version = shipment.Version - 1 },
                    new
                    {
                        status = shipment.Status,
                        shipment.Version,
                        reason = updated.CancellationReason,
                    }),
                cancellationToken);
        }

        var updatedProgress = await DeliveryFulfillmentQueries.ProgressAsync(
            database,
            tenantId,
            [deliveryRequestId],
            cancellationToken);
        context.SetVersionHeader(updated.Version);
        return Results.Ok(DeliveryRequestQueries.View(
            updated,
            deliveryLines,
            updatedProgress.GetValueOrDefault(deliveryRequestId)));
    }
}
