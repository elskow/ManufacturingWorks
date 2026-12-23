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
        IScopeAuthorizer scopeAuthorizer,
        PeriodCloseService closeService,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        FiscalPeriodReopenRequest? body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var period = await LockPeriodAsync(database, tenantId, fiscalPeriodId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No fiscal period matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.PeriodReopen, period.LegalEntityId, cancellationToken);

        request.RequireVersion(period.Version);

        var reason = (body?.Reason ?? "").Trim();

        if (reason.Length is < 1 or > 512)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_REASON_REQUIRED,
                "A reopen reason of 1 to 512 characters is required.",
                new Dictionary<string, string> { ["reason"] = "Required (1-512 characters)." });
        }

        if (period.Status != "closed")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED,
                "Only a closed fiscal period can be reopened.",
                new Dictionary<string, string> { ["status"] = period.Status });
        }

        if (period.ClosedAt is null)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED,
                "The fiscal period has not been closed yet; open it as the next period instead.",
                new Dictionary<string, string> { ["periodMonth"] = AccountingFormat.PeriodMonth(period.Year, period.Month) });
        }

        var openPeriodId = await database.FiscalPeriods
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == period.LegalEntityId
                && x.Id != period.Id
                && x.Status == "open")
            .OrderBy(x => x.Year)
            .ThenBy(x => x.Month)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var openPeriod = openPeriodId is { } openId
            ? await LockPeriodAsync(database, tenantId, openId, cancellationToken)
            : null;

        FiscalPeriod? closedOpenPeriod = null;

        if (openPeriod is not null)
        {
            if (!PeriodCloseService.IsImmediatelyPreceding(period, openPeriod))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED,
                    "Only the fiscal period immediately preceding the open period can be reopened.",
                    new Dictionary<string, string>
                    {
                        ["period"] = AccountingFormat.PeriodMonth(period.Year, period.Month),
                        ["latest"] = AccountingFormat.PeriodMonth(openPeriod.Year, openPeriod.Month),
                    });
            }

            var entity = await legalEntities.GetForTenant(tenantId, period.LegalEntityId, cancellationToken);
            var report = await closeService.ReconcileAsync(tenantId, entity, openPeriod, cancellationToken);
            var evaluation = closeService.BuildChecklist(openPeriod, report);

            await closeService.RecordControlDiscrepanciesAsync(
                openPeriod,
                evaluation,
                session.UserId,
                correlationId,
                now,
                cancellationToken);

            if (!evaluation.View.CanClose)
            {
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PERIOD_NOT_CLOSABLE,
                    "The currently open period must pass its close checklist before the preceding period can be reopened.",
                    PeriodCloseService.CloseRejectionFields(evaluation));
            }

            closedOpenPeriod = openPeriod with
            {
                Status = "closed",
                ClosedAt = now,
                ClosedByUserId = session.UserId,
                Version = openPeriod.Version + 1,
            };

            database.Entry(openPeriod).CurrentValues.SetValues(closedOpenPeriod);
            AddPeriodClosedOutbox(database, closedOpenPeriod, session.UserId, now, correlationId);
        }
        else
        {
            var latestClosed = await database.FiscalPeriods
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == period.LegalEntityId
                    && x.Status == "closed"
                    && x.ClosedAt != null)
                .OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .FirstOrDefaultAsync(cancellationToken);

            if (latestClosed is null || latestClosed.Id != period.Id)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED,
                    "Only the latest closed fiscal period can be reopened.",
                    new Dictionary<string, string>
                    {
                        ["period"] = AccountingFormat.PeriodMonth(period.Year, period.Month),
                        ["latest"] = latestClosed is null
                            ? ""
                            : AccountingFormat.PeriodMonth(latestClosed.Year, latestClosed.Month),
                    });
            }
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
                    periodId = period.Id,
                    periodMonth = AccountingFormat.PeriodMonth(period.Year, period.Month),
                    year = period.Year,
                    month = period.Month,
                    reopenedBy = session.UserId,
                    reopenedAt = now,
                    reason,
                    occurredAt = now,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The fiscal period changed while the request was processed.");
        }

        if (closedOpenPeriod is not null)
        {
            await auditTrail.Append(
                new AuditEntry(
                    "accounting.period.close",
                    "FiscalPeriod",
                    closedOpenPeriod.Id,
                    closedOpenPeriod.LegalEntityId,
                    new { status = "open" },
                    new { status = "closed", closedAt = now, closedBy = session.UserId }),
                cancellationToken);
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.period.reopen",
                "FiscalPeriod",
                period.Id,
                period.LegalEntityId,
                new { status = "closed", closedAt = previousClosedAt },
                new { status = "open", reopenedAt = now, reopenedBy = session.UserId, reason }),
            cancellationToken);

        httpContext.SetVersionHeader(reopened.Version);
        return Results.Ok(View(reopened));
    }
}
