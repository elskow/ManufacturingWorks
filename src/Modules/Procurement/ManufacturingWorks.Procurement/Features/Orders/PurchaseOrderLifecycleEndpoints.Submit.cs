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
    internal static async Task<IResult> Submit(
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

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);
        PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Submitted);

        var approvalDate = DateOnly.FromDateTime(now.UtcDateTime);
        var decision = await approvalWorkflow.Decide(
            new ApprovalQuery(
                order.LegalEntityId,
                "purchase_order",
                order.OrderedTotal,
                approvalDate),
            cancellationToken);
        ApprovalInstanceSnapshot? opened = null;

        if (decision.RequiresApproval)
        {
            opened = await approvalWorkflow.Open(
                "purchase_order",
                order.LegalEntityId,
                order.Id,
                order.OrderedTotal,
                order.Currency,
                approvalDate,
                cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                    "The approval configuration changed while opening the purchase order approval instance.");
        }

        var targetStatus = opened is null
            ? PurchaseOrderStatuses.Approved
            : PurchaseOrderStatuses.PendingApproval;

        PurchaseOrderLifecycle.EnsureTransition(PurchaseOrderStatuses.Submitted, targetStatus);

        var updated = order with
        {
            Version = order.Version + 1,
            Status = targetStatus,
            ApprovalInstanceId = opened?.InstanceId,
            ApprovalInstanceNumber = opened?.InstanceNumber ?? order.ApprovalInstanceNumber,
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
            Action = "submitted",
            ActorUserId = session.UserId,
            ApprovalInstanceId = opened?.InstanceId,
            CreatedAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "submitted",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, version = order.Version },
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
