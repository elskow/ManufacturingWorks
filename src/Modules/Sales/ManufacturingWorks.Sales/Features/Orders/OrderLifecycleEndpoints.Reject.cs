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
    internal static async Task<IResult> Reject(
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
        var body = await SalesRequest.OptionalBodyAsync<RejectSalesOrderRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status == SalesOrderStatuses.Rejected)
        {
            await transaction.RollbackAsync(cancellationToken);
            var rejectedLines = await SalesOrderQueries.LinesAsync(database, tenantId, salesOrderId, cancellationToken);
            context.SetVersionHeader(order.Version);
            return Results.Ok(SalesOrderQueries.View(order, rejectedLines));
        }

        OrderLifecycle.EnsureTransition(order.Status, SalesOrderStatuses.Rejected);

        var lines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);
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
            var updatedLine = line with
            {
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
            Status = SalesOrderStatuses.Rejected,
            RejectionReason = reason.Length == 0 ? null : reason,
            RejectedAt = now,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var currentLines = lines
            .OrderBy(x => x.LineNumber)
            .ToList();

        SalesOutbox.Publish(
            database,
            tenantId,
            "SalesOrderRejected",
            eventId => new
            {
                eventId,
                tenantId,
                occurredAt = now,
                salesOrderId = order.Id,
                order.DocumentNumber,
                order.LegalEntityId,
                reason = updated.RejectionReason,
                actorUserId = session.UserId,
                rejectedAt = now,
                releasedReservations = released
            },
            now,
            SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "rejected",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, reason = updated.RejectionReason, released }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, currentLines));
    }
}
