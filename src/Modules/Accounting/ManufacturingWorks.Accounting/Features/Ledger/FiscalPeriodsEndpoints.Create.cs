using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class FiscalPeriodsEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        PeriodCloseService closeService,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        FiscalPeriodCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.PeriodClose, body.LegalEntityId, cancellationToken);

        var (year, month) = ParseMonth(body.PeriodMonth);
        var requestedMonth = AccountingFormat.PeriodMonth(year, month);
        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"{tenantId:N}:{body.LegalEntityId:N}";

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);

        var openPeriodId = await database.FiscalPeriods
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == body.LegalEntityId
                && x.Status == "open")
            .OrderBy(x => x.Year)
            .ThenBy(x => x.Month)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var openPeriod = openPeriodId is { } id
            ? await LockPeriodAsync(database, tenantId, id, cancellationToken)
            : null;

        var anchor = openPeriod;

        if (anchor is null)
        {
            anchor = await database.FiscalPeriods
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Status == "closed"
                    && x.ClosedAt != null)
                .OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (anchor is not null && !IsNextMonth(anchor.Year, anchor.Month, year, month))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_OPEN_EXISTS,
                "The requested month is not immediately after the latest finalized period.",
                new Dictionary<string, string>
                {
                    ["openPeriod"] = AccountingFormat.PeriodMonth(anchor.Year, anchor.Month),
                    ["periodMonth"] = requestedMonth,
                });
        }

        var target = await database.FiscalPeriods
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Year == year
                    && x.Month == month,
                cancellationToken);

        if (target is not null)
        {
            if (target.Status == "open")
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PERIOD_OPEN_EXISTS,
                    "The fiscal period is already open.",
                    new Dictionary<string, string> { ["periodMonth"] = requestedMonth });
            }

            var hasEntries = await database.JournalEntries
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == body.LegalEntityId
                        && x.FiscalPeriodId == target.Id,
                    cancellationToken);

            if (target.ClosedAt is not null || hasEntries)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PERIOD_EXISTS,
                    "The fiscal period already has posted or closed activity.",
                    new Dictionary<string, string> { ["periodMonth"] = requestedMonth });
            }
        }

        FiscalPeriod? closedOpenPeriod = null;

        if (openPeriod is not null)
        {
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
                    "Opening the next period requires the current open period to pass its close checklist.",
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

        FiscalPeriod opened;

        if (target is not null)
        {
            opened = target with
            {
                Status = "open",
                ClosedAt = null,
                ClosedByUserId = null,
                Version = target.Version + 1,
            };

            database.Entry(target).CurrentValues.SetValues(opened);
        }
        else
        {
            var existingMonths = await database.FiscalPeriods
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Year == year)
                .Select(x => x.Month)
                .ToListAsync(cancellationToken);
            var existingMonthSet = existingMonths.ToHashSet();
            FiscalPeriod? newlyOpened = null;

            for (var candidate = 1; candidate <= 12; candidate++)
            {
                if (existingMonthSet.Contains(candidate))
                {
                    continue;
                }

                var row = new FiscalPeriod
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    LegalEntityId = body.LegalEntityId,
                    Year = year,
                    Month = candidate,
                    Status = candidate == month ? "open" : "closed",
                    Version = 1,
                };

                database.FiscalPeriods.Add(row);

                if (candidate == month)
                {
                    newlyOpened = row;
                }
            }

            opened = newlyOpened ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_EXISTS,
                "The fiscal period already exists for the legal entity.",
                new Dictionary<string, string> { ["periodMonth"] = requestedMonth });
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The fiscal period changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_EXISTS,
                "The fiscal period already exists for the legal entity.");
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
                "accounting.period.open",
                "FiscalPeriod",
                opened.Id,
                opened.LegalEntityId,
                null,
                new { period = requestedMonth, status = opened.Status }),
            cancellationToken);

        httpContext.SetVersionHeader(opened.Version);
        return Results.Created($"/api/v1/fiscal-periods/{opened.Id}", View(opened));
    }

    private static bool IsNextMonth(int earlierYear, int earlierMonth, int laterYear, int laterMonth) =>
        (earlierYear == laterYear && earlierMonth + 1 == laterMonth)
        || (earlierYear + 1 == laterYear && earlierMonth == 12 && laterMonth == 1);
}
