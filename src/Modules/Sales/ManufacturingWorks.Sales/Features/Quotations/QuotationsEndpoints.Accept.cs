using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static async Task<IResult> Accept(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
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

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);

        request.RequireVersion(quotation.Version);

        if (quotation.Status == QuotationStatuses.Accepted)
        {
            await transaction.RollbackAsync(cancellationToken);
            var acceptedLines = await QuotationQueries.LinesAsync(database, tenantId, quotationId, cancellationToken);
            context.SetVersionHeader(quotation.Version);
            return Results.Ok(QuotationQueries.View(quotation, acceptedLines));
        }

        if (quotation.Status != QuotationStatuses.Confirmed)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation in {quotation.Status} cannot be accepted until it is issued.",
                new Dictionary<string, string> { ["status"] = quotation.Status });
        }

        var entity = await legalEntities.Get(quotation.LegalEntityId, cancellationToken);

        if (Format.BusinessDate(entity.TimeZone, now) > quotation.ValidityEndDate)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_EXPIRED,
                "The quotation passed its validity end date.",
                new Dictionary<string, string> { ["validityEndDate"] = quotation.ValidityEndDate.ToString("yyyy-MM-dd") });
        }

        var updated = quotation with
        {
            Version = quotation.Version + 1,
            Status = QuotationStatuses.Accepted,
            AcceptedAt = now,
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
                "QuotationAccepted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId = quotation.Id,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    quotation.TotalAmount,
                    quotation.Currency,
                    acceptedAt = now,
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accepted",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = quotation.Status, quotation.Version },
                new { status = updated.Status, updated.Version, acceptedAt = now }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(QuotationQueries.View(updated, lines));
    }
}
