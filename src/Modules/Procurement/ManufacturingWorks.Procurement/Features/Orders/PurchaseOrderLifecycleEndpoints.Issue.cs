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
        PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Issued);

        var lines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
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
            IssuedAt = order.IssuedAt ?? now,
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
            Action = "issued",
            ActorUserId = session.UserId,
            ApprovalInstanceId = order.ApprovalInstanceId,
            CreatedAt = now,
        });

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
                new
                {
                    status = updated.Status,
                    updated.Version,
                    updated.ApprovalInstanceId,
                    updated.ApprovalInstanceNumber,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

}
