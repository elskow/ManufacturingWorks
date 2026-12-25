using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record JournalLineInput(
    Guid AccountId,
    decimal Debit,
    decimal Credit,
    string? Description,
    IReadOnlyDictionary<string, string>? Dimensions = null);

internal sealed record JournalSource(
    string Module,
    string DocumentType,
    Guid DocumentId,
    string EventType,
    Guid? SourceDeliveryId = null,
    Guid? MatchReferenceId = null);

internal sealed record JournalPosting(JournalEntry Entry);

internal sealed record FxConversion(
    string TransactionCurrency,
    string BaseCurrency,
    decimal Rate,
    bool ConvertLines);

internal static class JournalWriter
{
    internal const int RulesVersion = 1;

    internal static async Task<JournalPosting> CreateAsync(
        AccountingDbContext database,
        IDocumentNumbering numbering,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly entryDate,
        string currency,
        string description,
        JournalSource source,
        IReadOnlyList<JournalLineInput> lines,
        string idempotencyKey,
        Guid userId,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        FxConversion? fx = null)
    {
        var replay = await FindReplayAsync(database, tenantId, legalEntityId, idempotencyKey, source, cancellationToken);

        if (replay is not null)
        {
            return new JournalPosting(replay);
        }

        var period = await AccountingPeriods.LockForDateAsync(
            database,
            tenantId,
            legalEntityId,
            entryDate,
            cancellationToken);

        if (period is null || period.Status != "open")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_CLOSED,
                "No open fiscal period covers the entry date.",
                new Dictionary<string, string> { ["entryDate"] = entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        if (fx is { ConvertLines: true })
        {
            lines = ConvertLines(lines, fx.Rate);
        }

        var entryCurrency = fx?.BaseCurrency ?? currency;

        var prepared = Prepare(lines);

        var accountIds = prepared.Lines.Select(x => x.AccountId).Distinct().ToList();
        var inactive = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && accountIds.Contains(x.Id)
                && !x.IsActive)
            .Select(x => x.Code)
            .ToListAsync(cancellationToken);

        if (inactive.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_INACTIVE,
                "A journal line references an inactive account.",
                new Dictionary<string, string> { ["accounts"] = string.Join(", ", inactive) });
        }

        var number = (await FinancialNumbering.AllocateAsync(database, numbering,
            new DocumentNumberRequest("Accounting", "journal_entry", legalEntityId, tenantId),
            cancellationToken)).Value;

        var entryId = Guid.NewGuid();
        var entry = new JournalEntry
        {
            Id = entryId,
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            FiscalPeriodId = period.Id,
            Number = number,
            EntryDate = entryDate,
            SourceModule = source.Module,
            SourceType = source.DocumentType,
            SourceId = source.DocumentId,
            EventType = source.EventType,
            SourceDeliveryId = source.SourceDeliveryId,
            MatchReferenceId = source.MatchReferenceId,
            Description = Format.TrimTo(description, JournalEntry.DescriptionMaxLength),
            Status = JournalStatuses.Posted,
            PostingRuleVersion = RulesVersion,
            Currency = entryCurrency,
            TransactionCurrency = fx?.TransactionCurrency ?? currency,
            ExchangeRate = fx?.Rate ?? 1m,
            CorrelationId = correlationId,
            IdempotencyKey = idempotencyKey,
            PostedAt = now,
            PostedByUserId = userId,
            CreatedByUserId = userId,
            CreatedAt = now,
            Version = 1
        };

        var journalLines = prepared.Lines.Select((line, index) => new JournalLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            JournalEntryId = entryId,
            LineNo = index + 1,
            AccountId = line.AccountId,
            Debit = line.Debit,
            Credit = line.Credit,
            Currency = entryCurrency,
            Description = line.Description,
            Dimensions = AccountingJson.SerializeDimensions(line.Dimensions)
        }).ToList();

        database.JournalEntries.Add(entry);
        database.JournalLines.AddRange(journalLines);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "JournalEntryPosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId,
                    journalEntryId = entry.Id,
                    documentNumber = entry.Number,
                    source = new
                    {
                        module = source.Module,
                        documentType = source.DocumentType,
                        documentId = source.DocumentId,
                        deliveryId = source.SourceDeliveryId
                    },
                    entry.EventType,
                    entry.EntryDate,
                    entry.Currency,
                    entry.TransactionCurrency,
                    entry.ExchangeRate,
                    entry.MatchReferenceId,
                    totalDebit = prepared.TotalDebit,
                    totalCredit = prepared.TotalCredit,
                    postingRuleVersion = entry.PostingRuleVersion,
                    occurredAt = now
                },
                now,
                correlationId));

        return new JournalPosting(entry);
    }

    private static async Task<JournalEntry?> FindReplayAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string idempotencyKey,
        JournalSource source,
        CancellationToken cancellationToken)
    {
        var byKey = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (byKey is not null)
        {
            if (byKey.LegalEntityId != legalEntityId
                || !string.Equals(byKey.SourceType, source.DocumentType, StringComparison.Ordinal)
                || byKey.SourceId != source.DocumentId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key already posted another source document.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            return byKey;
        }

        return await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.SourceType == source.DocumentType
                    && x.SourceId == source.DocumentId,
                cancellationToken);
    }

    private static IReadOnlyList<JournalLineInput> ConvertLines(IReadOnlyList<JournalLineInput> lines, decimal rate)
    {
        var converted = lines
            .Select(line => line with
            {
                Debit = Amounts.ConvertCurrency(line.Debit, rate),
                Credit = Amounts.ConvertCurrency(line.Credit, rate)
            })
            .ToList();
        var difference = Amounts.RoundMoney(converted.Sum(x => x.Debit) - converted.Sum(x => x.Credit));

        if (difference != 0)
        {
            if (difference > 0)
            {
                var index = converted
                    .Select((line, position) => (line.Debit, position))
                    .MaxBy(x => x.Debit)
                    .position;
                converted[index] = converted[index] with { Debit = Amounts.RoundMoney(converted[index].Debit - difference) };
            }
            else
            {
                var index = converted
                    .Select((line, position) => (line.Credit, position))
                    .MaxBy(x => x.Credit)
                    .position;
                converted[index] = converted[index] with { Credit = Amounts.RoundMoney(converted[index].Credit + difference) };
            }
        }

        return converted;
    }

    private static PreparedJournal Prepare(IReadOnlyList<JournalLineInput> lines)
    {
        if (lines is null || lines.Count < 2)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_UNBALANCED,
                "A journal entry requires at least two lines.",
                new Dictionary<string, string> { ["lines"] = "At least two lines." });
        }

        var prepared = new List<JournalLineInput>(lines.Count);
        var totalDebit = 0m;
        var totalCredit = 0m;

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];

            if (line is null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A journal line may not be null.",
                    new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });
            }

            var debit = Amounts.RoundMoney(line.Debit);
            var credit = Amounts.RoundMoney(line.Credit);

            if ((debit > 0 && credit > 0) || (debit == 0 && credit == 0))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ENTRY_DIRECTION_INVALID,
                    "A line carries either a debit or a credit, never both and never neither.",
                    new Dictionary<string, string> { [$"lines[{index}]"] = "Exactly one of debit or credit." });
            }

            var description = string.IsNullOrWhiteSpace(line.Description)
                ? null
                : Format.TrimTo(line.Description.Trim(), JournalLine.DescriptionMaxLength);

            prepared.Add(line with
            {
                Debit = debit,
                Credit = credit,
                Description = description
            });

            totalDebit += debit;
            totalCredit += credit;
        }

        totalDebit = Amounts.RoundMoney(totalDebit);
        totalCredit = Amounts.RoundMoney(totalCredit);

        if (totalDebit != totalCredit || totalDebit == 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_UNBALANCED,
                "Total debits must equal total credits before a journal is stored.",
                new Dictionary<string, string>
                {
                    ["totalDebit"] = totalDebit.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["totalCredit"] = totalCredit.ToString("0.0000", CultureInfo.InvariantCulture)
                });
        }

        return new PreparedJournal(prepared, totalDebit, totalCredit);
    }

    private sealed record PreparedJournal(
        IReadOnlyList<JournalLineInput> Lines,
        decimal TotalDebit,
        decimal TotalCredit);
}
