using System.Globalization;
using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class JournalEntriesEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IUserDirectory users,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        JournalEntryCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.JournalManage, body.LegalEntityId, cancellationToken);

        if (body.EntryDate == default)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "entryDate is required.",
                new Dictionary<string, string> { ["entryDate"] = "Required." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");

        var reason = (body.Reason ?? "").Trim();

        if (reason.Length is 0 or > 512)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_REASON_REQUIRED,
                "A manual journal requires a reason of at most 512 characters.",
                new Dictionary<string, string> { ["reason"] = "Required, at most 512 characters." });
        }

        if (body.Lines is not { Count: >= 2 })
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_UNBALANCED,
                "A journal entry requires at least two lines.",
                new Dictionary<string, string> { ["lines"] = "At least two lines." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var period = await AccountingPeriods.LockForDateAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.EntryDate,
            cancellationToken);

        if (period is null || period.Status != "open")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_CLOSED,
                "No open fiscal period covers the entry date.",
                new Dictionary<string, string> { ["entryDate"] = body.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        var accounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == body.LegalEntityId)
            .ToDictionaryAsync(x => x.Code, cancellationToken);

        var entryId = Guid.NewGuid();
        var lines = new List<JournalLine>(body.Lines.Count);
        var totalDebit = 0m;
        var totalCredit = 0m;

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var line = body.Lines[index];

            if (line is null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A journal line may not be null.",
                    new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });
            }

            var accountCode = (line.AccountCode ?? "").Trim().ToUpperInvariant();

            if (accountCode.Length == 0 || !accounts.TryGetValue(accountCode, out var account))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ACCOUNT_MISSING,
                    "No account matches the line account code in the legal entity chart of accounts.",
                    new Dictionary<string, string> { [$"lines[{index}].accountCode"] = "A configured account code." });
            }

            if (!account.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ACCOUNT_INACTIVE,
                    $"Account {accountCode} is inactive.",
                    new Dictionary<string, string> { [$"lines[{index}].accountCode"] = "Active." });
            }

            if (ManualJournalAccounts.IsRestricted(account))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_MANUAL_JOURNAL_ACCOUNT_RESTRICTED,
                    $"Manual journals cannot post to control account {accountCode}.",
                    new Dictionary<string, string> { [$"lines[{index}].accountCode"] = "A non-control account." });
            }

            var debit = line.Debit is null
                ? 0m
                : AccountingFormat.ParseAmount(line.Debit, $"lines[{index}].debit");
            var credit = line.Credit is null
                ? 0m
                : AccountingFormat.ParseAmount(line.Credit, $"lines[{index}].credit");

            var debitCurrency = line.Debit is null
                ? currency
                : AccountingFormat.ParseCurrency(line.Debit, $"lines[{index}].debit");
            var creditCurrency = line.Credit is null
                ? currency
                : AccountingFormat.ParseCurrency(line.Credit, $"lines[{index}].credit");

            AccountingFormat.EnsureBaseCurrency(debitCurrency, currency);
            AccountingFormat.EnsureBaseCurrency(creditCurrency, currency);

            if ((debit > 0 && credit > 0) || (debit == 0 && credit == 0))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ENTRY_DIRECTION_INVALID,
                    "A line carries either a debit or a credit, never both and never neither.",
                    new Dictionary<string, string> { [$"lines[{index}]"] = "Exactly one of debit or credit." });
            }

            var description = (line.Description ?? "").Trim();

            if (description.Length > 256)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A line description may not exceed 256 characters.",
                    new Dictionary<string, string> { [$"lines[{index}].description"] = "At most 256 characters." });
            }

            totalDebit += debit;
            totalCredit += credit;

            lines.Add(new JournalLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                JournalEntryId = entryId,
                LineNo = index + 1,
                AccountId = account.Id,
                Debit = debit,
                Credit = credit,
                Currency = currency,
                Description = description.Length > 0 ? description : null,
                Dimensions = AccountingJson.SerializeDimensions(line.Dimensions)
            });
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

        var number = (await FinancialNumbering.AllocateAsync(database, numbering,
            new DocumentNumberRequest("Accounting", "journal_entry", body.LegalEntityId),
            cancellationToken)).Value;

        var entry = new JournalEntry
        {
            Id = entryId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            FiscalPeriodId = period.Id,
            Number = number,
            EntryDate = body.EntryDate,
            SourceModule = "Accounting",
            SourceType = "manual_journal",
            SourceId = entryId,
            EventType = "manual_journal",
            Description = reason,
            Reason = reason,
            Status = JournalStatuses.Draft,
            PostingRuleVersion = JournalWriter.RulesVersion,
            Currency = currency,
            TransactionCurrency = currency,
            ExchangeRate = 1m,
            CorrelationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext),
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1
        };

        database.JournalEntries.Add(entry);
        database.JournalLines.AddRange(lines);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            throw new Rejection(
                RejectionCodes.ACCOUNTING_JOURNAL_NUMBER_CONFLICT,
                "The journal number was allocated to another entry.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.journal.create",
                "JournalEntry",
                entry.Id,
                entry.LegalEntityId,
                null,
                new { entry.Number, entry.EntryDate, entry.Currency, entry.Reason, totalDebit, totalCredit }),
            cancellationToken);

        httpContext.SetVersionHeader(entry.Version);
        var view = await JournalEntryViews.BuildOneAsync(database, users, entry, cancellationToken);

        return Results.Created($"/api/v1/journal-entries/{entry.Id}", view);
    }

}
