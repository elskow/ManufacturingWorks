using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Sales;

internal static partial class OrderLifecycleEndpoints
{
    internal static async Task<IResult> Cancel(
        Guid salesOrderId,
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
        var body = await SalesRequest.OptionalBodyAsync<CancelSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status == SalesOrderStatuses.Cancelled)
        {
            await transaction.RollbackAsync(cancellationToken);
            var cancelledLines = await SalesOrderQueries.LinesAsync(database, tenantId, salesOrderId, cancellationToken);
            context.SetVersionHeader(order.Version);
            return Results.Ok(SalesOrderQueries.View(order, cancelledLines));
        }

        if (order.Status is not (SalesOrderStatuses.Draft
            or SalesOrderStatuses.Confirmed
            or SalesOrderStatuses.PartiallyReserved
            or SalesOrderStatuses.Reserved))
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_NOT_CANCELLABLE,
                $"A sales order in {order.Status} cannot be cancelled.",
                "status",
                order.Status);
        }

        var lines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);

        if (lines.Any(x => x.DeliveredQuantity > 0 || x.InvoicedQuantity > 0))
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_NOT_CANCELLABLE,
                "A sales order with delivered or invoiced quantity cannot be cancelled.",
                "status",
                order.Status);
        }

        OrderLifecycle.EnsureTransition(order.Status, SalesOrderStatuses.Cancelled);

        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            lines,
            cancellationToken);
        lines = projection.Lines.ToList();
        var reservationRows = projection.Rows.ToList();
        var released = 0;

        foreach (var row in reservationRows)
        {
            if (row.Quantity <= 0)
            {
                continue;
            }

            await reservations.Release(row.ReservationId, cancellationToken);
            released++;
        }

        if (reservationRows.Count > 0)
        {
            database.SalesOrderLineReservations.RemoveRange(reservationRows);
        }

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var cancelledQuantity = Math.Max(
                0,
                Amounts.RoundQuantity(
                    line.OrderedQuantity
                    - Math.Max(line.DeliveredQuantity, line.InvoicedQuantity)
                    - line.CancelledQuantity));

            var updatedLine = line with
            {
                CancelledQuantity = Amounts.RoundQuantity(line.CancelledQuantity + cancelledQuantity),
                ReservedQuantity = 0,
                BackorderQuantity = 0,
                ReservationId = null
            };

            SalesReservations.UpdateLine(database, updatedLine);
            lines[index] = updatedLine;
        }

        var reason = Format.Text(body?.Reason, "reason", 500, false);
        var updated = order with
        {
            Version = order.Version + 1,
            Status = SalesOrderStatuses.Cancelled,
            CancellationReason = reason.Length == 0 ? null : reason,
            CancelledAt = now,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var currentLines = lines
            .OrderBy(x => x.LineNumber)
            .ToList();

        SalesOutbox.Publish(
            database,
            tenantId,
            "SalesOrderCancelled",
            eventId => new
            {
                eventId,
                tenantId,
                occurredAt = now,
                salesOrderId = order.Id,
                order.DocumentNumber,
                order.LegalEntityId,
                reason = updated.CancellationReason,
                actorUserId = session.UserId,
                cancelledAt = now,
                releasedReservations = released
            },
            now,
            SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, reason = updated.CancellationReason, released }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, currentLines));
    }
}
