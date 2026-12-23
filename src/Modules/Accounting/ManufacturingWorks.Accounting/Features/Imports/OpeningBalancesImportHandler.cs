using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class OpeningBalancesImportHandler(
    AccountingDbContext database,
    ILegalEntityDirectory legalEntities,
    IScopeAuthorizer scopeAuthorizer,
    IDocumentNumbering numbering,
    IAuditTrail auditTrail) : IBulkImportHandler
{
    private static readonly string[] ImportColumns =
    [
        "legalEntityId",
        "entryDate",
        "accountCode",
        "debit",
        "credit",
        "description",
    ];

    private static readonly string[] ImportRequiredColumns =
    [
        "legalEntityId",
        "entryDate",
        "accountCode",
        "debit",
        "credit",
    ];

    public string Kind => "accounting.opening_balances";

    public string Title => "Opening balances";

    public string Permission => AccountingPermissions.JournalPost;

    public IReadOnlyList<string> Columns => ImportColumns;

    public IReadOnlyList<string> RequiredColumns => ImportRequiredColumns;

    public async Task<IReadOnlyList<ImportIssue>> ValidateAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(context.TenantId, rows, cancellationToken);
        return prepared.Issues;
    }

    public async Task<int> ImportAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(context.TenantId, rows, cancellationToken);

        if (prepared.Issues.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                "The opening-balances import has validation issues.");
        }

        var now = DateTimeOffset.UtcNow;
        var jobKey = context.JobId?.ToString("N") ?? StableDigest(context.CorrelationId)[..32];
        var journals = new List<(JournalEntry Entry, decimal TotalDebit)>();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        foreach (var entry in prepared.Entries)
        {
            var entity = prepared.Entities[entry.LegalEntityId];
            var dateKey = entry.EntryDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var idempotencyKey = $"import:{jobKey}:opening:{entry.LegalEntityId:N}:{dateKey}";
            var sourceId = StableGuid($"opening-balances:{context.TenantId:N}:{jobKey}:{entry.LegalEntityId:N}:{dateKey}");
            var posting = await JournalWriter.CreateAsync(
                database,
                numbering,
                context.TenantId,
                entry.LegalEntityId,
                entry.EntryDate,
                entity.BaseCurrency,
                "Opening balances",
                new JournalSource("Accounting", "opening_balance", sourceId, "opening_balance"),
                entry.Lines,
                idempotencyKey,
                context.ActorUserId,
                context.CorrelationId,
                now,
                cancellationToken);

            journals.Add((posting.Entry, entry.TotalDebit));
        }

        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.AppendMany(
            journals
                .Select(journal => new AuditEntry(
                    "accounting.journal.import",
                    "JournalEntry",
                    journal.Entry.Id,
                    journal.Entry.LegalEntityId,
                    null,
                    new
                    {
                        journal.Entry.Number,
                        journal.Entry.EntryDate,
                        journal.Entry.Description,
                        totalDebit = journal.TotalDebit,
                        jobId = context.JobId,
                    }))
                .ToList(),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return prepared.Entries.Sum(entry => entry.Lines.Count);
    }

    private async Task<PreparedImport> PrepareAsync(
        Guid tenantId,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var issues = new List<ImportIssue>();
        var issueRows = new HashSet<int>();
        var parsed = new List<BalanceRow>();

        void AddRowIssue(ImportRow row, Rejection rejection, string fallbackField)
        {
            var field = rejection.Fields?.Keys.FirstOrDefault();
            issues.Add(new ImportIssue(
                row.RowNumber,
                string.IsNullOrWhiteSpace(field) ? fallbackField : field,
                rejection.Code,
                rejection.Message));
            issueRows.Add(row.RowNumber);
        }

        void AddFieldIssue(ImportRow row, string field, string code, string message)
        {
            issues.Add(new ImportIssue(row.RowNumber, field, code, message));
            issueRows.Add(row.RowNumber);
        }

        foreach (var row in rows)
        {
            try
            {
                parsed.Add(Parse(row));
            }
            catch (Rejection rejection)
            {
                AddRowIssue(row, rejection, "accountCode");
            }
        }

        var entityErrors = new Dictionary<Guid, Rejection>();
        var entities = new Dictionary<Guid, LegalEntitySnapshot>();

        foreach (var entityId in parsed.Select(row => row.LegalEntityId).Distinct().ToArray())
        {
            try
            {
                await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, entityId, cancellationToken);
                var entity = await legalEntities.GetForTenant(tenantId, entityId, cancellationToken);

                if (!entity.IsActive)
                {
                    throw new Rejection(
                        RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE,
                        "The legal entity is inactive.");
                }

                entities[entityId] = entity;
            }
            catch (Rejection rejection)
            {
                entityErrors[entityId] = rejection;
            }
        }

        var authorizedRows = new List<BalanceRow>();

        foreach (var row in parsed)
        {
            if (entityErrors.TryGetValue(row.LegalEntityId, out var entityError))
            {
                AddRowIssue(row.Row, entityError, "legalEntityId");
                continue;
            }

            authorizedRows.Add(row);
        }

        var entityIds = authorizedRows.Select(row => row.LegalEntityId).Distinct().ToArray();
        var codes = authorizedRows.Select(row => row.AccountCode).Distinct(StringComparer.Ordinal).ToArray();
        var accounts = entityIds.Length == 0 || codes.Length == 0
            ? new Dictionary<(Guid LegalEntityId, string Code), Account>()
            : (await database.Accounts
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && entityIds.Contains(x.LegalEntityId)
                    && codes.Contains(x.Code))
                .ToListAsync(cancellationToken))
                .ToDictionary(x => (x.LegalEntityId, x.Code));

        var accountByRow = new Dictionary<int, Account>();

        foreach (var row in authorizedRows)
        {
            if (!accounts.TryGetValue((row.LegalEntityId, row.AccountCode), out var account))
            {
                AddFieldIssue(
                    row.Row,
                    "accountCode",
                    RejectionCodes.ACCOUNTING_ACCOUNT_MISSING,
                    $"No account {row.AccountCode} exists for the legal entity.");
                continue;
            }

            if (!account.IsActive)
            {
                AddFieldIssue(
                    row.Row,
                    "accountCode",
                    RejectionCodes.ACCOUNTING_ACCOUNT_INACTIVE,
                    $"Account {row.AccountCode} is inactive.");
                continue;
            }

            if (ManualJournalAccounts.IsRestricted(account))
            {
                AddFieldIssue(
                    row.Row,
                    "accountCode",
                    RejectionCodes.ACCOUNTING_MANUAL_JOURNAL_ACCOUNT_RESTRICTED,
                    $"Opening balances cannot post directly to control account {row.AccountCode}.");
                continue;
            }

            accountByRow[row.Row.RowNumber] = account;
        }

        var entries = new List<PreparedEntry>();
        var groups = parsed
            .GroupBy(row => (row.LegalEntityId, row.EntryDate))
            .OrderBy(group => group.Min(row => row.Row.RowNumber))
            .ToList();

        foreach (var group in groups)
        {
            var groupRows = group.OrderBy(row => row.Row.RowNumber).ToList();
            var hasInvalidRow = groupRows.Any(row => issueRows.Contains(row.Row.RowNumber));

            if (hasInvalidRow)
            {
                foreach (var row in groupRows.Where(row => !issueRows.Contains(row.Row.RowNumber)))
                {
                    AddFieldIssue(
                        row.Row,
                        "entryDate",
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "The opening-balance entry group has invalid rows and cannot be imported.");
                }

                continue;
            }

            var totalDebit = Amounts.RoundMoney(groupRows.Sum(row => row.Debit));
            var totalCredit = Amounts.RoundMoney(groupRows.Sum(row => row.Credit));

            if (groupRows.Count < 2 || totalDebit == 0m || totalDebit != totalCredit)
            {
                foreach (var row in groupRows)
                {
                    AddFieldIssue(
                        row.Row,
                        "entryDate",
                        RejectionCodes.ACCOUNTING_UNBALANCED,
                        $"Opening balances for {row.EntryDate:yyyy-MM-dd} must have at least two lines with equal debits and credits; debit {totalDebit:0.0000}, credit {totalCredit:0.0000}.");
                }

                continue;
            }

            entries.Add(new PreparedEntry(
                group.Key.LegalEntityId,
                group.Key.EntryDate,
                groupRows.Select(row => new JournalLineInput(
                    accountByRow[row.Row.RowNumber].Id,
                    row.Debit,
                    row.Credit,
                    row.Description)).ToList(),
                totalDebit));
        }

        return new PreparedImport(entries, entities, issues);
    }

    private static BalanceRow Parse(ImportRow row)
    {
        var legalEntityId = ImportParsing.RequiredGuid(row.Value("legalEntityId"), "legalEntityId");
        var entryDate = ImportParsing.Date(row.Value("entryDate"), "entryDate");
        var accountCode = ImportParsing.RequiredText(row.Value("accountCode"), "accountCode", 32).ToUpperInvariant();
        var debit = ParseAmount(row.Value("debit"), "debit");
        var credit = ParseAmount(row.Value("credit"), "credit");

        if ((debit > 0m && credit > 0m) || (debit == 0m && credit == 0m))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_DIRECTION_INVALID,
                "An opening balance line carries either a debit or a credit, never both and never neither.",
                new Dictionary<string, string> { ["debit"] = "Exactly one of debit or credit." });
        }

        var description = ImportParsing.OptionalText(row.Value("description"), "description", 256);
        return new BalanceRow(row, legalEntityId, entryDate, accountCode, debit, credit, description);
    }

    private static decimal ParseAmount(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0m;
        }

        var amount = Amounts.RoundMoney(ImportParsing.Decimal(value, field));

        if (amount < 0m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                "An opening balance amount may not be negative.",
                new Dictionary<string, string> { [field] = "Non-negative." });
        }

        return amount;
    }

    private static string StableDigest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static Guid StableGuid(string value) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));

    private sealed record BalanceRow(
        ImportRow Row,
        Guid LegalEntityId,
        DateOnly EntryDate,
        string AccountCode,
        decimal Debit,
        decimal Credit,
        string? Description);

    private sealed record PreparedEntry(
        Guid LegalEntityId,
        DateOnly EntryDate,
        IReadOnlyList<JournalLineInput> Lines,
        decimal TotalDebit);

    private sealed record PreparedImport(
        IReadOnlyList<PreparedEntry> Entries,
        IReadOnlyDictionary<Guid, LegalEntitySnapshot> Entities,
        IReadOnlyList<ImportIssue> Issues);
}
