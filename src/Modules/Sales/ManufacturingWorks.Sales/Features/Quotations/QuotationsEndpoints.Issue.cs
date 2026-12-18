using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static async Task<IResult> Issue(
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

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, quotation.LegalEntityId, cancellationToken);

        request.RequireVersion(quotation.Version);

        if (quotation.Status == QuotationStatuses.Confirmed)
        {
            await transaction.RollbackAsync(cancellationToken);
            var confirmedLines = await QuotationQueries.LinesAsync(database, tenantId, quotationId, cancellationToken);
            context.SetVersionHeader(quotation.Version);
            return Results.Ok(QuotationQueries.View(quotation, confirmedLines));
        }

        if (quotation.Status != QuotationStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_TRANSITION_INVALID,
                $"A quotation in {quotation.Status} cannot be issued.",
                new Dictionary<string, string> { ["status"] = quotation.Status });
        }

        if (quotation.ValidityEndDate <= quotation.QuotationDate)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_EXPIRED,
                "A quotation requires a non-zero validity period before it can be issued.",
                new Dictionary<string, string> { ["validityEndDate"] = quotation.ValidityEndDate.ToString("yyyy-MM-dd") });
        }

        var lines = await QuotationQueries.LinesAsync(database, tenantId, quotationId, cancellationToken);

        if (lines.Count == 0 || lines.All(x => x.UnitPrice <= 0))
        {
            throw new Rejection(
                RejectionCodes.SALES_PRICE_NOT_FOUND,
                "A quotation requires at least one priced line before it can be issued.",
                new Dictionary<string, string> { ["lines"] = "At least one priced line." });
        }

        var updated = quotation with
        {
            Version = quotation.Version + 1,
            Status = QuotationStatuses.Confirmed,
            UpdatedAt = now,
        };

        database.Entry(quotation).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "QuotationIssued",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId = quotation.Id,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    quotation.ValidityEndDate,
                    quotation.TotalAmount,
                    quotation.Currency,
                    issuedAt = now,
                    lines = lines.Select(x => new
                    {
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.UnitPrice,
                        x.PriceSource,
                        x.PriceReferenceId,
                        x.DiscountPercent,
                        x.LineAmount,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "issued",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = quotation.Status, quotation.Version },
                new { status = updated.Status, updated.Version, issuedAt = now }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(QuotationQueries.View(updated, lines));
    }
}
