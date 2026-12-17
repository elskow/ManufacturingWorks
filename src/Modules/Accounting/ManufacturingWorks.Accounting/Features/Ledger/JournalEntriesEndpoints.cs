using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record JournalLineRequest(
    string? AccountCode,
    MoneyPayload? Debit,
    MoneyPayload? Credit,
    Dictionary<string, string>? Dimensions,
    string? Description);

internal sealed record JournalEntryCreateRequest(
    Guid LegalEntityId,
    DateOnly EntryDate,
    string? Currency,
    string? Reason,
    List<JournalLineRequest>? Lines);

internal sealed record JournalEntryReversalRequest(DateOnly ReversalDate, string? Reason);

internal static partial class JournalEntriesEndpoints
{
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
