using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static partial class PurchaseOrderLifecycleEndpoints
{
    internal static async Task<IResult> Cancel(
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

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var hasReceipts = lines.Any(x => x.ReceivedQuantity > 0)
            || await database.GoodsReceipts.AnyAsync(
                x => x.TenantId == tenantId && x.PurchaseOrderId == order.Id,
                cancellationToken);

        if (hasReceipts)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RECEIPTS_EXIST,
                "A purchase order with a goods receipt cannot be cancelled.",
                new Dictionary<string, string> { ["purchaseOrderId"] = order.Id.ToString() });
        }

        PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Cancelled);

        foreach (var line in lines)
        {
            var remaining = PurchaseOrderQueries.Remaining(line);

            if (remaining <= 0)
            {
                continue;
            }

            var updatedLine = line with
            {
                CancelledQuantity = Amounts.RoundQuantity(line.CancelledQuantity + remaining),
                CancelledAt = now,
            };

            database.Entry(line).CurrentValues.SetValues(updatedLine);
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = PurchaseOrderStatuses.Cancelled,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PurchaseOrderCancelled",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    purchaseOrderId = order.Id,
                    order.DocumentNumber,
                    cancelledAt = now,
                    version = updated.Version,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, version = order.Version },
                new { status = updated.Status, version = updated.Version }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }
}
