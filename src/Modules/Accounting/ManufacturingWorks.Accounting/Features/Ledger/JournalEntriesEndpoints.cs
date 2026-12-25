using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record JournalLineRequest(
    string? AccountCode, MoneyPayload? Debit, MoneyPayload? Credit,
    Dictionary<string, string>? Dimensions, string? Description);

internal sealed record JournalEntryCreateRequest(
    Guid LegalEntityId, DateOnly EntryDate, string? Currency, string? Reason, List<JournalLineRequest>? Lines);

internal sealed record JournalEntryReversalRequest(DateOnly ReversalDate, string? Reason);

internal static partial class JournalEntriesEndpoints
{
    private static string RequireReason(string? value, string message)
    {
        var reason = (value ?? "").Trim();

        if (reason.Length is 0 or > 512)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_REASON_REQUIRED,
                message,
                "reason",
                "Required, at most 512 characters.");
        }

        return reason;
    }

    internal static Task<FiscalPeriod?> FindPeriodAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly date,
        CancellationToken cancellationToken) =>
        database.FiscalPeriods
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Year == date.Year
                    && x.Month == date.Month,
                cancellationToken);

    private static Task<JournalEntry?> LockEntryAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid journalEntryId,
        CancellationToken cancellationToken) =>
        database.JournalEntries
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.journal_entries
                WHERE tenant_id = {tenantId} AND id = {journalEntryId}
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);
}
