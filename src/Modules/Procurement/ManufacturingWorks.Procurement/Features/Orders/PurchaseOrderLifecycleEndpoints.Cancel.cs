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
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);
        PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Cancelled);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var hasReceipts = lines.Any(x => x.ReceivedQuantity > 0);

        if (hasReceipts && !await scopeAuthorizer.Allows(ProcurementPermissions.OrderApprove, order.LegalEntityId, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_WAIVE_REQUIRED,
                "Cancelling a purchase order that holds receipts requires the waive permission.",
                new Dictionary<string, string> { ["permission"] = ProcurementPermissions.OrderApprove });
        }

        foreach (var line in lines)
        {
            var remaining = PurchaseOrderQueries.Remaining(line);

            if (remaining <= 0)
            {
                continue;
            }

            var updatedLine = line.ReceivedQuantity > 0
                ? line with
                {
                    WaivedQuantity = Amounts.RoundQuantity(line.WaivedQuantity + remaining),
                    WaivedAt = now,
                }
                : line with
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

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "cancelled",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, version = order.Version },
                new { status = updated.Status, version = updated.Version, waived = hasReceipts }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
