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
    internal static async Task<IResult> CancelLine(
        Guid salesOrderId,
        Guid lineId,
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
        var body = await SalesRequest.OptionalBodyAsync<CancelSalesOrderLineRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status is not (SalesOrderStatuses.Confirmed
            or SalesOrderStatuses.PartiallyReserved
            or SalesOrderStatuses.Reserved
            or SalesOrderStatuses.PartiallyDelivered
            or SalesOrderStatuses.PartiallyInvoiced))
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
                $"A sales order in {order.Status} cannot cancel a line.",
                "status",
                order.Status);
        }

        var trackedLines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);
        var targetIndex = trackedLines.FindIndex(x => x.Id == lineId);

        if (targetIndex < 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No sales order line matches the identifier.",
                "lineId",
                lineId.ToString());
        }

        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            trackedLines,
            cancellationToken);
        var lines = projection.Lines.ToList();
        targetIndex = lines.FindIndex(x => x.Id == lineId);
        var line = lines[targetIndex];

        var fulfilled = Math.Max(line.DeliveredQuantity, line.InvoicedQuantity);
        var remaining = Amounts.RoundQuantity(
            line.OrderedQuantity - fulfilled - line.ReservedQuantity - line.CancelledQuantity);

        if (remaining <= 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUANTITY_INVALID,
                "Nothing remains to cancel on this line.",
                "quantity",
                "No remaining quantity.");
        }

        var quantity = remaining;

        if (!string.IsNullOrWhiteSpace(body?.Quantity))
        {
            if (!decimal.TryParse(
                    body.Quantity,
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out var requested))
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUANTITY_INVALID,
                    "A decimal quantity is required.",
                    "quantity",
                    "A decimal quantity is required.");
            }

            quantity = Amounts.RoundQuantity(requested);

            if (quantity <= 0 || quantity > remaining)
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUANTITY_INVALID,
                    "The cancelled quantity must be positive and cannot exceed the remaining quantity.",
                    new Dictionary<string, string>
                    {
                        ["quantity"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["remaining"] = remaining.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }
        }

        var cancelledQuantity = Amounts.RoundQuantity(line.CancelledQuantity + quantity);
        var updatedLine = line with
        {
            CancelledQuantity = cancelledQuantity,
            BackorderQuantity = Math.Max(
                0,
                Amounts.RoundQuantity(
                    line.OrderedQuantity - line.ReservedQuantity - line.DeliveredQuantity - cancelledQuantity))
        };

        SalesReservations.UpdateLine(database, updatedLine);
        lines[targetIndex] = updatedLine;

        var reason = Format.Text(body?.Reason, "reason", 500, false);
        var nextStatus = CancelledOrderStatus(lines) ?? OrderLifecycle.AfterFulfillment(lines, order.Status);

        if (nextStatus == order.Status)
        {
            nextStatus = OrderLifecycle.AfterReserve(lines, order.Status);
        }

        if (nextStatus != order.Status)
        {
            OrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            CancellationReason = nextStatus == SalesOrderStatuses.Cancelled && reason.Length > 0
                ? reason
                : order.CancellationReason,
            CancelledAt = nextStatus == SalesOrderStatuses.Cancelled ? now : order.CancelledAt,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        SalesOutbox.Publish(
            database,
            tenantId,
            "SalesOrderLineCancelled",
            eventId => new
            {
                eventId,
                tenantId,
                occurredAt = now,
                salesOrderId = order.Id,
                order.DocumentNumber,
                order.LegalEntityId,
                salesOrderLineId = lineId,
                cancelledQuantity = quantity,
                reason = reason.Length == 0 ? null : reason,
                actorUserId = session.UserId,
                status = nextStatus,
                releasedReservations = 0
            },
            now,
            SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "line_cancelled",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, salesOrderLineId = lineId, cancelledQuantity = quantity, released = 0 }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(SalesOrderQueries.View(updated, lines.OrderBy(x => x.LineNumber).ToList()));
    }

    private static string? CancelledOrderStatus(IReadOnlyList<SalesOrderLine> lines) =>
        lines.Count > 0
        && lines.All(x => x.DeliveredQuantity == 0
            && x.InvoicedQuantity == 0
            && Amounts.RoundQuantity(x.CancelledQuantity) >= Amounts.RoundQuantity(x.OrderedQuantity))
            ? SalesOrderStatuses.Cancelled
            : null;
}
