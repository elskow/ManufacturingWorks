using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class FiscalPeriodsEndpoints
{
    internal static async Task<IResult> Close(
        Guid fiscalPeriodId,
        AccountingDbContext database,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.JournalPost);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var period = await LockPeriodAsync(database, tenantId, fiscalPeriodId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No fiscal period matches the identifier.");

        request.RequireVersion(period.Version);

        if (period.Status == "closed")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_NOT_CLOSABLE,
                "The fiscal period is already closed.",
                new Dictionary<string, string> { ["status"] = period.Status });
        }

        var hasDrafts = await database.JournalEntries
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.FiscalPeriodId == period.Id
                    && x.Status == JournalStatuses.Draft,
                cancellationToken);

        if (hasDrafts)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_NOT_CLEAN,
                "Draft journal entries remain in the fiscal period.",
                new Dictionary<string, string> { ["fiscalPeriodId"] = period.Id.ToString() });
        }

        var closed = period with
        {
            Status = "closed",
            ClosedAt = now,
            ClosedByUserId = session.UserId,
            Version = period.Version + 1,
        };

        database.Entry(period).CurrentValues.SetValues(closed);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PeriodClosed",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = period.LegalEntityId,
                    fiscalPeriodId = period.Id,
                    periodMonth = AccountingFormat.PeriodMonth(period.Year, period.Month),
                    year = period.Year,
                    month = period.Month,
                    closedBy = session.UserId,
                    closedAt = now,
                    occurredAt = now,
                },
                now,
                AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The fiscal period changed while the request was processed.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.period.close",
                "FiscalPeriod",
                period.Id,
                period.LegalEntityId,
                new { status = "open" },
                new { status = "closed", closedAt = now, closedBy = session.UserId }),
            cancellationToken);

        httpContext.SetVersionHeader(closed.Version);
        return Results.Ok(View(closed));
    }

}
