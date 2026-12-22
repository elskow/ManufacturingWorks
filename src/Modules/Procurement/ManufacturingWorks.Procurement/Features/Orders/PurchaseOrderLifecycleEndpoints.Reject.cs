using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static partial class PurchaseOrderLifecycleEndpoints
{
    internal static async Task<IResult> Reject(
        Guid purchaseOrderId,
        RejectPurchaseOrderRequest body,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IApprovalWorkflow approvalWorkflow,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var reason = Format.Text(body.Reason, "reason", 500, true);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderApprove, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status is not (PurchaseOrderStatuses.Submitted or PurchaseOrderStatuses.PendingApproval))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A purchase order in {order.Status} cannot be rejected.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        if (order.ApprovalInstanceId is { } instanceId)
        {
            await approvalWorkflow.Reject(instanceId, reason, cancellationToken);
        }
        else if (order.CreatedBy == session.UserId)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "The creator cannot reject the own purchase order.");
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = PurchaseOrderStatuses.Rejected,
            RejectionReason = reason,
            ApprovalInstanceId = null,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        database.ApprovalActions.Add(new ApprovalAction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = order.LegalEntityId,
            EntityType = "PurchaseOrder",
            EntityId = order.Id,
            EntityVersion = updated.Version,
            Action = "rejected",
            ActorUserId = session.UserId,
            Reason = reason,
            ApprovalInstanceId = order.ApprovalInstanceId,
            CreatedAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "rejected",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, version = order.Version },
                new
                {
                    status = updated.Status,
                    version = updated.Version,
                    reason,
                    order.ApprovalInstanceId,
                    updated.ApprovalInstanceNumber,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }
}
