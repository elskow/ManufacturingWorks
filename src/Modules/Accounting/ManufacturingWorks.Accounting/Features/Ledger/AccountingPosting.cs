using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ManufacturingWorks.Accounting;

public sealed class AccountingPosting(
    AccountingDbContext database,
    IDocumentNumbering numbering,
    ILegalEntityDirectory legalEntities,
    IExchangeRateReader fxRates,
    IHttpContextAccessor httpContextAccessor,
    IAuditTrail auditTrail) : IAccountingPosting
{
    private IDbContextTransaction? _periodLock;
    public async Task<PostingResult> Post(PostingRequest request, CancellationToken cancellationToken)
    {
        var tenantId = request.TenantId;
        var idempotencyKey = (request.IdempotencyKey ?? "").Trim();

        if (tenantId == Guid.Empty || request.ActorUserId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_REQUEST_INVALID,
                "A posting request carries its tenant and its actor.");
        }

        if (idempotencyKey.Length is 0 or > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "IdempotencyKey is required and may not exceed 200 characters.");
        }

        var sourceModule = (request.Source?.Module ?? "").Trim();
        var sourceType = (request.Source?.DocumentType ?? "").Trim();
        var sourceId = request.Source?.DocumentId ?? Guid.Empty;
        var eventType = (request.EventType ?? "").Trim();

        if (sourceModule.Length is 0 or > 48
            || sourceType.Length is 0 or > 64
            || sourceId == Guid.Empty
            || eventType.Length is 0 or > 64)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_REQUEST_INVALID,
                "A source document, an event type, and a legal entity are required.");
        }

        var replay = await FindReplayAsync(database, tenantId, request.LegalEntityId, idempotencyKey, sourceType, sourceId, cancellationToken);

        if (replay is not null)
        {
            return new PostingResult(replay.Id, replay.Number);
        }

        var entity = await legalEntities.GetForTenant(tenantId, request.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(request.Currency, "currency");
        var baseCurrency = entity.BaseCurrency;
        var exchangeRate = 1m;

        if (!string.Equals(currency, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            var rate = await fxRates.GetRateAsync(
                tenantId,
                currency,
                baseCurrency,
                request.EffectiveDate,
                cancellationToken);

            if (rate is null)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                    $"No {currency}->{baseCurrency} exchange rate is effective on or before {request.EffectiveDate:yyyy-MM-dd}.",
                    new Dictionary<string, string>
                    {
                        ["currency"] = $"An exchange rate {currency}->{baseCurrency} effective on or before the posting date."
                    });
            }

            exchangeRate = rate.Value;
        }

        var period = await JournalEntriesEndpoints.FindPeriodAsync(
            database,
            tenantId,
            request.LegalEntityId,
            request.EffectiveDate,
            cancellationToken);

        if (period is null || period.Status != "open")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_CLOSED,
                "No open fiscal period covers the effective date.",
                new Dictionary<string, string> { ["effectiveDate"] = request.EffectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        var rule = await database.PostingRules
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == request.LegalEntityId
                    && x.EventType == eventType
                    && x.IsActive,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_RULE_MISSING,
                $"No active posting rule covers {eventType} for the legal entity.",
                new Dictionary<string, string> { ["eventType"] = eventType });

        if (rule.DebitAccountId is not { } debitAccountId || rule.CreditAccountId is not { } creditAccountId)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_RULE_MISSING,
                "The active posting rule does not carry a debit and credit account.");
        }

        var accountIds = new[] { debitAccountId, creditAccountId };
        var inactiveAccounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == request.LegalEntityId
                && accountIds.Contains(x.Id)
                && !x.IsActive)
            .Select(x => x.Code)
            .ToListAsync(cancellationToken);

        if (inactiveAccounts.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_INACTIVE,
                "The posting rule references an inactive account.",
                new Dictionary<string, string> { ["accounts"] = string.Join(", ", inactiveAccounts) });
        }

        if (request.Amounts is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_AMOUNT_MISSING,
                "A posting request carries at least one amount.");
        }

        var now = DateTimeOffset.UtcNow;
        var entryId = Guid.NewGuid();
        var lines = new List<JournalLine>(request.Amounts.Count * 2);
        var lineNo = 1;
        var totalDebit = 0m;
        var totalCredit = 0m;

        foreach (var amount in request.Amounts)
        {
            if (amount is null)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_POSTING_AMOUNT_MISSING,
                    "A posting amount may not be null.");
            }

            var value = Amounts.ConvertCurrency(amount.Amount, exchangeRate);

            if (value <= 0)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                    "Every posting amount is greater than zero.",
                    new Dictionary<string, string> { ["code"] = amount.Code ?? "" });
            }

            var description = string.IsNullOrWhiteSpace(amount.Code)
                ? eventType
                : $"{eventType} {amount.Code.Trim()}";

            lines.Add(new JournalLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                JournalEntryId = entryId,
                LineNo = lineNo++,
                AccountId = debitAccountId,
                Debit = value,
                Credit = 0,
                Currency = baseCurrency,
                Description = Format.TrimTo(description, JournalLine.DescriptionMaxLength),
                Dimensions = AccountingJson.SerializeDimensions(request.Dimensions)
            });
            lines.Add(new JournalLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                JournalEntryId = entryId,
                LineNo = lineNo++,
                AccountId = creditAccountId,
                Debit = 0,
                Credit = value,
                Currency = baseCurrency,
                Description = Format.TrimTo(description, JournalLine.DescriptionMaxLength),
                Dimensions = AccountingJson.SerializeDimensions(request.Dimensions)
            });

            totalDebit += value;
            totalCredit += value;
        }

        totalDebit = Amounts.RoundMoney(totalDebit);
        totalCredit = Amounts.RoundMoney(totalCredit);

        if (totalDebit != totalCredit || totalDebit == 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_UNBALANCED,
                "The generated journal entry does not balance.",
                new Dictionary<string, string>
                {
                    ["totalDebit"] = totalDebit.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["totalCredit"] = totalCredit.ToString("0.0000", CultureInfo.InvariantCulture)
                });
        }

        var existingTransaction = database.Database.CurrentTransaction;
        var ownsTransaction = existingTransaction is null;
        await using var ownedTransaction = ownsTransaction
            ? await database.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var transaction = existingTransaction ?? ownedTransaction!;

        var raced = await FindReplayAsync(database, tenantId, request.LegalEntityId, idempotencyKey, sourceType, sourceId, cancellationToken);

        if (raced is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            _periodLock = null;
            return new PostingResult(raced.Id, raced.Number);
        }

        var lockedPeriod = await AccountingPeriods.LockByIdAsync(
            database,
            tenantId,
            period.Id,
            cancellationToken);

        if (lockedPeriod is null
            || lockedPeriod.LegalEntityId != request.LegalEntityId
            || lockedPeriod.Status != "open")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_CLOSED,
                "The fiscal period closed while the posting was processed.",
                new Dictionary<string, string> { ["effectiveDate"] = request.EffectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        var number = (await FinancialNumbering.AllocateAsync(database, numbering,
            new DocumentNumberRequest("Accounting", "journal_entry", request.LegalEntityId, tenantId),
            cancellationToken)).Value;

        var entry = new JournalEntry
        {
            Id = entryId,
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            FiscalPeriodId = period.Id,
            Number = number,
            EntryDate = request.EffectiveDate,
            SourceModule = sourceModule,
            SourceType = sourceType,
            SourceId = sourceId,
            EventType = eventType,
            Description = eventType,
            Status = JournalStatuses.Posted,
            PostingRuleVersion = rule.Version,
            Currency = baseCurrency,
            TransactionCurrency = currency,
            ExchangeRate = exchangeRate,
            CorrelationId = string.IsNullOrWhiteSpace(request.CorrelationId)
                ? AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext)
                : request.CorrelationId,
            IdempotencyKey = idempotencyKey,
            PostedAt = now,
            PostedByUserId = request.ActorUserId,
            CreatedByUserId = request.ActorUserId,
            CreatedAt = now,
            Version = 1
        };

        database.JournalEntries.Add(entry);
        database.JournalLines.AddRange(lines);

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
                    source = new { module = sourceModule, documentType = sourceType, documentId = sourceId, deliveryId = entry.SourceDeliveryId },
                    entry.EventType,
                    entry.EntryDate,
                    entry.Currency,
                    entry.TransactionCurrency,
                    entry.ExchangeRate,
                    totalDebit,
                    totalCredit,
                    postingRuleVersion = rule.Version,
                    occurredAt = now
                },
                now,
                AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);

            if (ownsTransaction || _periodLock is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                _periodLock = null;
            }
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            _periodLock = null;

            var duplicate = await FindReplayAsync(
                database,
                tenantId,
                request.LegalEntityId,
                idempotencyKey,
                sourceType,
                sourceId,
                cancellationToken);

            if (duplicate is not null)
            {
                return new PostingResult(duplicate.Id, duplicate.Number);
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The source document was posted concurrently under another identity.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.journal.post",
                "JournalEntry",
                entry.Id,
                entry.LegalEntityId,
                null,
                new
                {
                    entry.Number,
                    source = new { module = sourceModule, documentType = sourceType, documentId = sourceId },
                    entry.EventType,
                    totalDebit,
                    totalCredit,
                    postingRuleVersion = rule.Version
                },
                TenantId: tenantId,
                ActorUserId: request.ActorUserId),
            cancellationToken);

        return new PostingResult(entry.Id, entry.Number);
    }

    public async Task<IAccountingPeriodLock> LockPeriod(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset effectiveAt,
        CancellationToken cancellationToken)
    {
        var entity = await legalEntities.GetForTenant(tenantId, legalEntityId, cancellationToken);
        var date = DateOnly.FromDateTime(
            TimeZoneInfo.TryFindSystemTimeZoneById(entity.TimeZone, out var zone)
                ? TimeZoneInfo.ConvertTime(effectiveAt, zone).DateTime
                : effectiveAt.UtcDateTime);

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var period = await AccountingPeriods.LockForDateAsync(
                database,
                tenantId,
                legalEntityId,
                date,
                cancellationToken);

            if (period is null || period.Status != "open")
            {
                await transaction.RollbackAsync(cancellationToken);
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PERIOD_CLOSED,
                    "No open fiscal period covers the effective date.",
                    new Dictionary<string, string> { ["effectiveDate"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
            }

            _periodLock = transaction;
            return new PeriodLock(this, transaction);
        }
        catch
        {
            if (!ReferenceEquals(_periodLock, transaction))
            {
                await transaction.DisposeAsync();
            }

            throw;
        }
    }

    private sealed class PeriodLock(AccountingPosting owner, IDbContextTransaction transaction) : IAccountingPeriodLock
    {
        public async ValueTask DisposeAsync()
        {
            if (ReferenceEquals(owner._periodLock, transaction))
            {
                owner._periodLock = null;
                await transaction.RollbackAsync();
            }

            await transaction.DisposeAsync();
        }
    }

    private static async Task<JournalEntry?> FindReplayAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string idempotencyKey,
        string sourceType,
        Guid sourceId,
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
                || byKey.SourceType != sourceType
                || byKey.SourceId != sourceId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key already posted a different source document.",
                    new Dictionary<string, string> { ["IdempotencyKey"] = "Already used." });
            }

            return byKey;
        }

        return await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.SourceType == sourceType
                    && x.SourceId == sourceId,
                cancellationToken);
    }
}
