using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static async Task<IResult> Reject(
        Guid quotationId,
        SalesDbContext database,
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
        var body = await SalesRequest.OptionalBodyAsync<RejectQuotationRequest>(request, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);

        request.RequireVersion(quotation.Version);

        if (quotation.Status == QuotationStatuses.Rejected)
        {
            await transaction.RollbackAsync(cancellationToken);
            var rejectedLines = await QuotationQueries.LinesAsync(database, tenantId, quotationId, cancellationToken);
            context.SetVersionHeader(quotation.Version);
            return Results.Ok(QuotationQueries.View(quotation, rejectedLines));
        }

        if (quotation.Status != QuotationStatuses.Confirmed)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation in {quotation.Status} cannot be rejected.",
                new Dictionary<string, string> { ["status"] = quotation.Status });
        }

        var reason = Format.Text(body?.Reason, "reason", 500, false);
        var updated = quotation with
        {
            Version = quotation.Version + 1,
            Status = QuotationStatuses.Rejected,
            RejectionReason = reason.Length == 0 ? null : reason,
            RejectedAt = now,
            UpdatedAt = now,
        };

        database.Entry(quotation).CurrentValues.SetValues(updated);

        var lines = await QuotationQueries.LinesAsync(
            database,
            tenantId,
            quotationId,
            cancellationToken);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "QuotationRejected",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId = quotation.Id,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    reason = updated.RejectionReason,
                    actorUserId = session.UserId,
                    rejectedAt = now,
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "rejected",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = quotation.Status, quotation.Version },
                new { status = updated.Status, updated.Version, reason = updated.RejectionReason, rejectedAt = now }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(QuotationQueries.View(updated, lines));
    }
}
