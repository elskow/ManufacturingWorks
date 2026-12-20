using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static partial class PurchaseOrderLifecycleEndpoints
{
    internal static async Task<IResult> Approve(
        Guid purchaseOrderId,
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

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderApprove, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status != PurchaseOrderStatuses.PendingApproval || order.ApprovalInstanceId is not { } instanceId)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A purchase order in {order.Status} is not awaiting approval.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Approved);

        if (order.CreatedBy == session.UserId)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "The creator cannot approve the own purchase order.");
        }

        var instance = await approvalWorkflow.Approve(instanceId, null, cancellationToken);

        var finalApproved = string.Equals(instance.Status, "approved", StringComparison.Ordinal);
        var updated = order with
        {
            Version = order.Version + 1,
            Status = finalApproved ? PurchaseOrderStatuses.Approved : PurchaseOrderStatuses.PendingApproval,
            ApprovalInstanceId = instance.InstanceId,
            ApprovalInstanceNumber = instance.InstanceNumber,
            RejectionReason = null,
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
            Action = "approved",
            ActorUserId = session.UserId,
            Reason = instance.Reason,
            ApprovalInstanceId = instance.InstanceId,
            CreatedAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "approved",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, version = order.Version, order.ApprovalInstanceId },
                new
                {
                    status = updated.Status,
                    version = updated.Version,
                    updated.ApprovalInstanceId,
                    updated.ApprovalInstanceNumber,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }
}
