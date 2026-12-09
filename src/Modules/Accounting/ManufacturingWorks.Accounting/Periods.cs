using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record FiscalPeriodCreateRequest(Guid LegalEntityId, string? PeriodMonth);

internal static class FiscalPeriodsEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = AccountingRequest.Limit(request);
        var cursor = AccountingRequest.PeriodCursorValue(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var query = database.FiscalPeriods
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (from is { } start)
        {
            query = query.Where(x => x.Year > start.Year || (x.Year == start.Year && x.Month >= start.Month));
        }

        if (to is { } end)
        {
            query = query.Where(x => x.Year < end.Year || (x.Year == end.Year && x.Month <= end.Month));
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.Year > after.Year
                || (x.Year == after.Year && x.Month > after.Month)
                || (x.Year == after.Year && x.Month == after.Month && x.Id > after.Id));
        }

        var (rows, hasMore) = await AccountingPaging.PageAsync(
            query.OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodePeriodCursor(rows[^1].Year, rows[^1].Month, rows[^1].Id)
                : null,
            hasMore);

        return Results.Ok(new PageView<FiscalPeriodView>(rows.Select(View).ToList(), page));
    }

    internal static async Task<IResult> Create(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        FiscalPeriodCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.JournalPost);
        var tenantId = session.RequiredTenantId;

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var (year, month) = ParseMonth(body.PeriodMonth);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"{tenantId:N}:{body.LegalEntityId:N}";

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);

        var duplicate = await database.FiscalPeriods
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Year == year
                    && x.Month == month,
                cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                "ACCOUNTING_PERIOD_EXISTS",
                "The fiscal period already exists for the legal entity.",
                new Dictionary<string, string> { ["periodMonth"] = AccountingFormat.PeriodMonth(year, month) });
        }

        var openExists = await database.FiscalPeriods
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Status == "open",
                cancellationToken);

        if (openExists)
        {
            throw new Rejection(
                "ACCOUNTING_PERIOD_OPEN_EXISTS",
                "The legal entity already has an open fiscal period.",
                new Dictionary<string, string> { ["legalEntityId"] = body.LegalEntityId.ToString() });
        }

        var period = new FiscalPeriod
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Year = year,
            Month = month,
            Status = "open",
            Version = 1,
        };

        database.FiscalPeriods.Add(period);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            throw new Rejection(
                "ACCOUNTING_PERIOD_EXISTS",
                "The fiscal period already exists for the legal entity.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.period.open",
                "FiscalPeriod",
                period.Id,
                period.LegalEntityId,
                null,
                new { period.Year, period.Month, period.Status }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{period.Version}\"";
        return Results.Created($"/api/v1/fiscal-periods/{period.Id}", View(period));
    }

    internal static async Task<IResult> Close(
        Guid fiscalPeriodId,
        AccountingDbContext database,
        IServiceProvider services,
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
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No fiscal period matches the identifier.");

        AccountingRequest.RequireVersion(request, period.Version);

        if (period.Status == "closed")
        {
            throw new Rejection(
                "ACCOUNTING_PERIOD_NOT_CLOSABLE",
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
                "ACCOUNTING_PERIOD_NOT_CLEAN",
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
                AccountingRequestContext.CorrelationId(httpContextAccessor)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The fiscal period changed while the request was processed.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.period.close",
                "FiscalPeriod",
                period.Id,
                period.LegalEntityId,
                new { status = "open" },
                new { status = "closed", closedAt = now, closedBy = session.UserId }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{closed.Version}\"";
        return Results.Ok(View(closed));
    }

    internal static async Task<IResult> Reopen(
        Guid fiscalPeriodId,
        AccountingDbContext database,
        IServiceProvider services,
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
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No fiscal period matches the identifier.");

        AccountingRequest.RequireVersion(request, period.Version);

        if (period.Status != "closed")
        {
            throw new Rejection(
                "ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED",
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
                "ACCOUNTING_PERIOD_REOPEN_UNSUPPORTED",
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
                AccountingRequestContext.CorrelationId(httpContextAccessor)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The fiscal period changed while the request was processed.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.period.reopen",
                "FiscalPeriod",
                period.Id,
                period.LegalEntityId,
                new { status = "closed", closedAt = previousClosedAt },
                new { status = "open", reopenedAt = now, reopenedBy = session.UserId }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{reopened.Version}\"";
        return Results.Ok(View(reopened));
    }

    private static (int Year, int Month) ParseMonth(string? value)
    {
        var text = (value ?? "").Trim();

        if (text.Length != 7
            || text[4] != '-'
            || !int.TryParse(text[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || !int.TryParse(text[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var month)
            || year is < 2000 or > 9999
            || month is < 1 or > 12)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "periodMonth must use the YYYY-MM format.",
                new Dictionary<string, string> { ["periodMonth"] = "YYYY-MM." });
        }

        return (year, month);
    }

    private static Task<FiscalPeriod?> LockPeriodAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid fiscalPeriodId,
        CancellationToken cancellationToken) =>
        database.FiscalPeriods
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.fiscal_periods
                WHERE tenant_id = {tenantId} AND id = {fiscalPeriodId}
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

    private static FiscalPeriodView View(FiscalPeriod period) => new(
        period.Id,
        period.LegalEntityId,
        AccountingFormat.PeriodMonth(period.Year, period.Month),
        period.Status,
        period.ClosedByUserId,
        period.ClosedAt,
        period.Version);
}
