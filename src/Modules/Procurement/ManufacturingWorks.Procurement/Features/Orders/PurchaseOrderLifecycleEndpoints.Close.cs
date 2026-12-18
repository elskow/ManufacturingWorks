using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static partial class PurchaseOrderLifecycleEndpoints
{
    internal static async Task<IResult> Close(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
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
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderApprove, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);
        PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Closed);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);

        if (lines.Any(x => PurchaseOrderQueries.Remaining(x) > 0))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_NOT_CLOSABLE,
                "A purchase order closes only when received plus cancelled plus waived equals ordered on every line.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = PurchaseOrderStatuses.Closed,
            ClosedAt = now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PurchaseOrderClosed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    purchaseOrderId = order.Id,
                    order.DocumentNumber,
                    closedAt = now,
                    totals = new
                    {
                        ordered = lines.Sum(x => x.OrderedQuantity),
                        received = lines.Sum(x => x.ReceivedQuantity),
                        cancelled = lines.Sum(x => x.CancelledQuantity),
                        waived = lines.Sum(x => x.WaivedQuantity),
                    },
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "closed",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, version = order.Version },
                new { status = updated.Status, version = updated.Version, closedAt = now }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }
}
