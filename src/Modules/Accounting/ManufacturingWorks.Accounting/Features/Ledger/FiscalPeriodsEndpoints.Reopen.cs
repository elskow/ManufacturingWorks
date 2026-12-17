using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class FiscalPeriodsEndpoints
{
    internal static async Task<IResult> Reopen(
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

        if (period.Status != "closed")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED,
                "Only a closed fiscal period can be reopened.",
                new Dictionary<string, string> { ["status"] = period.Status });
        }

        var latest = await database.FiscalPeriods
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == period.LegalEntityId)
            .OrderByDescending(x => x.Year)
            .ThenByDescending(x => x.Month)
            .FirstAsync(cancellationToken);

        var immediatelyPrecedesLatest =
            (latest.Year == period.Year && latest.Month == period.Month)
            || (latest.Year == period.Year && latest.Month == period.Month + 1)
            || (latest.Year == period.Year + 1 && period.Month == 12 && latest.Month == 1);

        if (!immediatelyPrecedesLatest)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED,
                "Only the fiscal period immediately preceding the latest period can be reopened.",
                new Dictionary<string, string>
                {
                    ["period"] = AccountingFormat.PeriodMonth(period.Year, period.Month),
                    ["latest"] = AccountingFormat.PeriodMonth(latest.Year, latest.Month),
                });
        }

        var previousClosedAt = period.ClosedAt;
        var reopened = period with
        {
            Status = "open",
            ClosedAt = null,
            ClosedByUserId = null,
            Version = period.Version + 1,
        };

        database.Entry(period).CurrentValues.SetValues(reopened);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "PeriodReopened",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = period.LegalEntityId,
                    fiscalPeriodId = period.Id,
                    periodMonth = AccountingFormat.PeriodMonth(period.Year, period.Month),
                    year = period.Year,
                    month = period.Month,
                    reopenedBy = session.UserId,
                    reopenedAt = now,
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
                "accounting.period.reopen",
                "FiscalPeriod",
                period.Id,
                period.LegalEntityId,
                new { status = "closed", closedAt = previousClosedAt },
                new { status = "open", reopenedAt = now, reopenedBy = session.UserId }),
            cancellationToken);

        httpContext.SetVersionHeader(reopened.Version);
        return Results.Ok(View(reopened));
    }

}
