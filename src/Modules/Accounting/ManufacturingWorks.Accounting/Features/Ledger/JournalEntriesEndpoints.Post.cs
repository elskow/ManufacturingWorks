using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class JournalEntriesEndpoints
{
    internal static async Task<IResult> Post(
        Guid journalEntryId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IAuditTrail auditTrail,
        IApprovalWorkflow approvalWorkflow,
        IUserDirectory users,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;

        var existingByKey = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (existingByKey is not null)
        {
            if (existingByKey.Id != journalEntryId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key already posted another journal entry.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, existingByKey.LegalEntityId, cancellationToken);

            httpContext.SetVersionHeader(existingByKey.Version);
            return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, existingByKey, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var entry = await LockEntryAsync(database, tenantId, journalEntryId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No journal entry matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, entry.LegalEntityId, cancellationToken);

        if (entry.Status == JournalStatuses.Posted)
        {
            if (entry.IdempotencyKey == idempotencyKey)
            {
                await transaction.CommitAsync(cancellationToken);
                httpContext.SetVersionHeader(entry.Version);
                return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, entry, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE,
                "The journal entry is already posted and cannot be posted again.",
                new Dictionary<string, string> { ["status"] = entry.Status });
        }

        if (entry.Status != JournalStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE,
                "Only a draft journal entry can be posted.",
                new Dictionary<string, string> { ["status"] = entry.Status });
        }

        request.RequireVersion(entry.Version);

        if (entry.SourceType == "manual_journal"
            && entry.CreatedByUserId == session.UserId
            && await approvalWorkflow.RequiresSegregation(entry.LegalEntityId, "journal_entry", entry.EntryDate, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "A manual journal is posted by a user other than its author when the legal entity's approval configuration requires segregation.",
                new Dictionary<string, string>
                {
                    ["createdByUserId"] = entry.CreatedByUserId.ToString(),
                    ["postedByUserId"] = session.UserId.ToString()
                });
        }

        if (string.IsNullOrWhiteSpace(entry.Reason))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_REASON_REQUIRED,
                "A manual journal requires a reason before posting.",
                new Dictionary<string, string> { ["reason"] = "Required." });
        }

        var period = await AccountingPeriods.LockByIdAsync(
            database,
            tenantId,
            entry.FiscalPeriodId,
            cancellationToken);

        if (period is null
            || period.LegalEntityId != entry.LegalEntityId
            || period.Status != "open")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_CLOSED,
                "The fiscal period of the entry is closed.",
                new Dictionary<string, string> { ["entryDate"] = entry.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        var entity = await legalEntities.Get(entry.LegalEntityId, cancellationToken);
        var baseCurrency = entity.BaseCurrency;
        var exchangeRate = 1m;

        if (!string.Equals(entry.Currency, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            var rate = await fxRates.GetRateAsync(
                tenantId,
                entry.Currency,
                baseCurrency,
                entry.EntryDate,
                cancellationToken);

            if (rate is null)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                    $"No {entry.Currency}->{baseCurrency} exchange rate is effective on or before {entry.EntryDate:yyyy-MM-dd}.",
                    new Dictionary<string, string>
                    {
                        ["currency"] = $"An exchange rate {entry.Currency}->{baseCurrency} effective on or before the entry date."
                    });
            }

            exchangeRate = rate.Value;
        }

        var lines = await database.JournalLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.JournalEntryId == entry.Id)
            .ToListAsync(cancellationToken);

        if (lines.Count < 2)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_UNBALANCED, "A posted journal entry requires at least two lines.");
        }

        var accountIds = lines.Select(x => x.AccountId).Distinct().ToList();
        var accounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == entry.LegalEntityId
                && accountIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        var inactiveAccounts = accounts
            .Where(x => !x.IsActive)
            .Select(x => x.Code)
            .ToList();

        if (inactiveAccounts.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_INACTIVE,
                "A journal line references an inactive account.",
                new Dictionary<string, string> { ["accounts"] = string.Join(", ", inactiveAccounts) });
        }

        if (entry.SourceType == "manual_journal")
        {
            var restrictedAccount = accounts
                .Where(ManualJournalAccounts.IsRestricted)
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .FirstOrDefault();

            if (restrictedAccount is not null)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_MANUAL_JOURNAL_ACCOUNT_RESTRICTED,
                    $"Manual journals cannot post to control account {restrictedAccount.Code}.",
                    new Dictionary<string, string> { ["accountCode"] = restrictedAccount.Code });
            }
        }

        var totalDebit = Amounts.RoundMoney(lines.Sum(x => x.Debit));
        var totalCredit = Amounts.RoundMoney(lines.Sum(x => x.Credit));

        if (totalDebit != totalCredit || totalDebit == 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_UNBALANCED,
                "Total debits must equal total credits before a journal is posted.",
                new Dictionary<string, string>
                {
                    ["totalDebit"] = totalDebit.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["totalCredit"] = totalCredit.ToString("0.0000", CultureInfo.InvariantCulture)
                });
        }

        var postedTotalDebit = totalDebit;
        var postedTotalCredit = totalCredit;

        if (exchangeRate != 1m)
        {
            var trackedLines = await database.JournalLines
                .Where(x => x.TenantId == tenantId && x.JournalEntryId == entry.Id)
                .ToListAsync(cancellationToken);
            var converted = new Dictionary<Guid, JournalLine>();

            foreach (var line in trackedLines)
            {
                var convertedLine = line with
                {
                    Debit = Amounts.ConvertCurrency(line.Debit, exchangeRate),
                    Credit = Amounts.ConvertCurrency(line.Credit, exchangeRate),
                    Currency = baseCurrency
                };
                converted[line.Id] = convertedLine;
                database.Entry(line).CurrentValues.SetValues(convertedLine);
            }

            postedTotalDebit = Amounts.RoundMoney(converted.Values.Sum(x => x.Debit));
            postedTotalCredit = Amounts.RoundMoney(converted.Values.Sum(x => x.Credit));
            var difference = Amounts.RoundMoney(postedTotalDebit - postedTotalCredit);

            if (difference != 0)
            {
                var largestDebit = converted.Values
                    .Where(x => x.Debit > 0)
                    .OrderByDescending(x => x.Debit)
                    .First();
                var adjusted = largestDebit with { Debit = Amounts.RoundMoney(largestDebit.Debit - difference) };
                converted[largestDebit.Id] = adjusted;
                var trackedLargest = trackedLines.Single(x => x.Id == largestDebit.Id);
                database.Entry(trackedLargest).CurrentValues.SetValues(adjusted);
                postedTotalDebit = Amounts.RoundMoney(postedTotalDebit - difference);
            }
        }

        var posted = entry with
        {
            Status = JournalStatuses.Posted,
            PostingRuleVersion = entry.PostingRuleVersion ?? JournalWriter.RulesVersion,
            Currency = baseCurrency,
            TransactionCurrency = entry.Currency,
            ExchangeRate = exchangeRate,
            PostedAt = now,
            PostedByUserId = session.UserId,
            IdempotencyKey = idempotencyKey,
            Version = entry.Version + 1
        };

        database.Entry(entry).CurrentValues.SetValues(posted);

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
                    legalEntityId = entry.LegalEntityId,
                    journalEntryId = entry.Id,
                    documentNumber = entry.Number,
                    entry.SourceModule,
                    entry.SourceType,
                    entry.SourceId,
                    entry.EventType,
                    entry.EntryDate,
                    entry.Currency,
                    TransactionCurrency = entry.Currency,
                    ExchangeRate = exchangeRate,
                    totalDebit = postedTotalDebit,
                    totalCredit = postedTotalCredit,
                    postingRuleVersion = posted.PostingRuleVersion,
                    sourceDeliveryId = entry.SourceDeliveryId,
                    occurredAt = now
                },
                now,
                AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var duplicate = await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (duplicate is not null && duplicate.Id == journalEntryId)
            {
                httpContext.SetVersionHeader(duplicate.Version);
                return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, duplicate, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key already posted another journal entry.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.journal.post",
                "JournalEntry",
                entry.Id,
                entry.LegalEntityId,
                new { status = JournalStatuses.Draft },
                new { Number = entry.Number, totalDebit, totalCredit }),
            cancellationToken);

        httpContext.SetVersionHeader(posted.Version);
        return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, posted, cancellationToken));
    }

}
