using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record FiscalPeriodCreateRequest(Guid LegalEntityId, string? PeriodMonth);
internal sealed record FiscalPeriodReopenRequest(string? Reason);

internal static partial class FiscalPeriodsEndpoints
{
    internal static (int Year, int Month) ParseMonth(string? value)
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
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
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

    internal static void AddPeriodClosedOutbox(
        AccountingDbContext database,
        FiscalPeriod period,
        Guid actorUserId,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                period.TenantId,
                eventId,
                "PeriodClosed",
                new
                {
                    eventId,
                    tenantId = period.TenantId,
                    legalEntityId = period.LegalEntityId,
                    periodId = period.Id,
                    periodMonth = AccountingFormat.PeriodMonth(period.Year, period.Month),
                    year = period.Year,
                    month = period.Month,
                    closedBy = actorUserId,
                    closedAt = period.ClosedAt ?? now,
                    occurredAt = now,
                },
                now,
                correlationId));
    }
}
