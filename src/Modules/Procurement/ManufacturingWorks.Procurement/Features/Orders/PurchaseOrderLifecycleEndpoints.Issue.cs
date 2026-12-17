using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static partial class PurchaseOrderLifecycleEndpoints
{
    internal static async Task<IResult> Issue(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.OrderApprove);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        request.RequireVersion(order.Version);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var approvalInstanceId = order.ApprovalInstanceId;

        if (order.Status != PurchaseOrderStatuses.Approved)
        {
            PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Approved);

            if (order.CreatedBy == session.UserId)
            {
                throw new Rejection(
                    RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                    "The creator cannot approve the own purchase order.");
            }

            approvalInstanceId ??= Guid.NewGuid();

            database.ApprovalActions.Add(new ApprovalAction
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = order.LegalEntityId,
                EntityType = "PurchaseOrder",
                EntityId = order.Id,
                EntityVersion = order.Version + 1,
                Action = "approved",
                ActorUserId = session.UserId,
                ApprovalInstanceId = approvalInstanceId,
                CreatedAt = now,
            });
        }

        PurchaseOrderLifecycle.EnsureTransition(PurchaseOrderStatuses.Approved, PurchaseOrderStatuses.Issued);

        var issuedStatus = PurchaseOrderStatuses.Issued;

        if (lines.Any(x => x.ReceivedQuantity > 0))
        {
            PurchaseOrderLifecycle.EnsureTransition(PurchaseOrderStatuses.Issued, PurchaseOrderStatuses.PartiallyReceived);
            issuedStatus = PurchaseOrderStatuses.PartiallyReceived;
        }

        var updated = order with
        {
            Version = order.Version + 1,
            Status = issuedStatus,
            ApprovalInstanceId = approvalInstanceId,
            IssuedAt = order.IssuedAt ?? now,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PurchaseOrderIssued",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    purchaseOrderId = order.Id,
                    version = updated.Version,
                    order.DocumentNumber,
                    order.SupplierId,
                    order.LegalEntityId,
                    order.Currency,
                    lines = lines.Select(x => new
                    {
                        x.ItemId,
                        orderedQuantity = x.OrderedQuantity,
                        unitPrice = x.UnitPrice,
                        promisedDate = x.PromisedDate,
                    }),
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "issued",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { status = order.Status, order.Version },
                new { status = updated.Status, updated.Version, updated.ApprovalInstanceId }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
