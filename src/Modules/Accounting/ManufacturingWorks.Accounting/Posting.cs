using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record PostingRuleCreateRequest(
    Guid LegalEntityId,
    string? SourceEventType,
    string? DebitAccountCode,
    string? CreditAccountCode,
    string? ControlAccountCode);

internal sealed record PostingRuleVersionCreateRequest(
    string? DebitAccountCode,
    string? CreditAccountCode,
    string? ControlAccountCode);

internal static class PostingRulesEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? sourceEventType,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = AccountingRequest.Limit(request);
        var cursor = AccountingRequest.Cursor(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var query = database.PostingRules
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity && x.IsActive);

        if (!string.IsNullOrWhiteSpace(sourceEventType))
        {
            query = query.Where(x => x.EventType == sourceEventType.Trim());
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await AccountingPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? AccountingRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<PostingRuleView>(rows.Select(View).ToList(), page));
    }

    internal static async Task<IResult> Create(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        PostingRuleCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.AccountManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var eventType = (body.SourceEventType ?? "").Trim();

        if (eventType.Length is 0 or > 64)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "sourceEventType is required and may not exceed 64 characters.",
                new Dictionary<string, string> { ["sourceEventType"] = "Required, at most 64 characters." });
        }

        var debit = await ResolveAccountAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.DebitAccountCode,
            "debitAccountCode",
            cancellationToken);
        var credit = await ResolveAccountAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.CreditAccountCode,
            "creditAccountCode",
            cancellationToken);
        var control = await ResolveControlAccountAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.ControlAccountCode,
            cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var active = await LockActiveRuleAsync(
            database,
            tenantId,
            body.LegalEntityId,
            eventType,
            cancellationToken);

        var ruleId = active?.RuleId ?? Guid.NewGuid();
        var version = (active?.Version ?? 0) + 1;

        if (active is not null)
        {
            database.Entry(active).CurrentValues.SetValues(active with
            {
                IsActive = false,
                SupersededAt = now,
            });
        }

        var rule = new PostingRule
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RuleId = ruleId,
            Version = version,
            LegalEntityId = body.LegalEntityId,
            EventType = eventType,
            DebitAccountId = debit.Id,
            CreditAccountId = credit.Id,
            ControlAccountId = control?.Id,
            EffectiveFrom = now,
            IsActive = true,
        };

        database.PostingRules.Add(rule);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "ACCOUNTING_POSTING_RULE_VERSION_CONFLICT",
                "Another rule version for the legal entity and event type was activated concurrently.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.postingrule.create",
                "PostingRule",
                rule.RuleId,
                rule.LegalEntityId,
                null,
                new
                {
                    rule.RuleId,
                    rule.Version,
                    rule.EventType,
                    debitAccountCode = debit.Code,
                    creditAccountCode = credit.Code,
                    controlAccountCode = control?.Code,
                }),
            cancellationToken);

        return Results.Created(
            $"/api/v1/posting-rules/{rule.RuleId}",
            new PostingRuleView(rule.RuleId, rule.LegalEntityId, rule.EventType, rule.Version, rule.Id, rule.Version));
    }

    internal static async Task<IResult> CreateVersion(
        Guid postingRuleId,
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        PostingRuleVersionCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.AccountManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var active = await LockActiveRuleByRuleIdAsync(database, tenantId, postingRuleId, cancellationToken);

        if (active is null)
        {
            var exists = await database.PostingRules
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.RuleId == postingRuleId, cancellationToken);

            throw exists
                ? new Rejection(
                    "ACCOUNTING_POSTING_RULE_SUPERSEDED",
                    "The posting rule has no active version to supersede.")
                : new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No posting rule matches the identifier.");
        }

        AccountingRequest.RequireVersion(request, active.Version);

        var entity = await legalEntities.Get(active.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var debit = await ResolveAccountAsync(
            database,
            tenantId,
            active.LegalEntityId,
            body.DebitAccountCode,
            "debitAccountCode",
            cancellationToken);
        var credit = await ResolveAccountAsync(
            database,
            tenantId,
            active.LegalEntityId,
            body.CreditAccountCode,
            "creditAccountCode",
            cancellationToken);
        var control = await ResolveControlAccountAsync(
            database,
            tenantId,
            active.LegalEntityId,
            body.ControlAccountCode,
            cancellationToken);

        database.Entry(active).CurrentValues.SetValues(active with
        {
            IsActive = false,
            SupersededAt = now,
        });

        var version = new PostingRule
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RuleId = active.RuleId,
            Version = active.Version + 1,
            LegalEntityId = active.LegalEntityId,
            EventType = active.EventType,
            DebitAccountId = debit.Id,
            CreditAccountId = credit.Id,
            ControlAccountId = control?.Id,
            EffectiveFrom = now,
            IsActive = true,
        };

        database.PostingRules.Add(version);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "ACCOUNTING_POSTING_RULE_VERSION_CONFLICT",
                "Another rule version for the legal entity and event type was activated concurrently.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.postingrule.version",
                "PostingRule",
                version.RuleId,
                version.LegalEntityId,
                new { version = active.Version },
                new
                {
                    version = version.Version,
                    debitAccountCode = debit.Code,
                    creditAccountCode = credit.Code,
                    controlAccountCode = control?.Code,
                }),
            cancellationToken);

        return Results.Created(
            $"/api/v1/posting-rules/{version.RuleId}",
            new PostingRuleVersionView(
                version.Id,
                version.RuleId,
                version.Version,
                version.LegalEntityId,
                version.EventType,
                debit.Code,
                credit.Code,
                control?.Code,
                true,
                version.EffectiveFrom));
    }

    private static async Task<Account> ResolveAccountAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string? code,
        string field,
        CancellationToken cancellationToken)
    {
        var normalized = (code ?? "").Trim().ToUpperInvariant();

        if (normalized.Length is 0 or > 32)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} is required and may not exceed 32 characters.",
                new Dictionary<string, string> { [field] = "Required, at most 32 characters." });
        }

        var account = await database.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && x.Code == normalized,
                cancellationToken)
            ?? throw new Rejection(
                "ACCOUNTING_ACCOUNT_MISSING",
                $"No account matches {field} for the legal entity.",
                new Dictionary<string, string> { [field] = normalized });

        if (!account.IsActive)
        {
            throw new Rejection(
                "ACCOUNTING_ACCOUNT_INACTIVE",
                $"Account {account.Code} is inactive.",
                new Dictionary<string, string> { [field] = account.Code });
        }

        return account;
    }

    private static async Task<Account?> ResolveControlAccountAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string? code,
        CancellationToken cancellationToken)
    {
        var normalized = (code ?? "").Trim().ToUpperInvariant();

        if (normalized.Length == 0)
        {
            return null;
        }

        if (normalized.Length > 32)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "controlAccountCode may not exceed 32 characters.",
                new Dictionary<string, string> { ["controlAccountCode"] = "At most 32 characters." });
        }

        var account = await database.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && x.Code == normalized,
                cancellationToken);

        if (account is null || !account.IsActive || !account.IsControl)
        {
            throw new Rejection(
                "ACCOUNTING_CONTROL_ACCOUNT_MISSING",
                "No active control account matches controlAccountCode for the legal entity.",
                new Dictionary<string, string> { ["controlAccountCode"] = normalized });
        }

        return account;
    }

    private static Task<PostingRule?> LockActiveRuleByRuleIdAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid ruleId,
        CancellationToken cancellationToken) =>
        database.PostingRules
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.posting_rules
                WHERE tenant_id = {tenantId}
                  AND rule_id = {ruleId}
                  AND is_active
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

    private static Task<PostingRule?> LockActiveRuleAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string eventType,
        CancellationToken cancellationToken) =>
        database.PostingRules
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.posting_rules
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {legalEntityId}
                  AND event_type = {eventType}
                  AND is_active
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

    private static PostingRuleView View(PostingRule rule) => new(
        rule.RuleId,
        rule.LegalEntityId,
        rule.EventType,
        rule.Version,
        rule.Id,
        rule.Version);
}

public sealed class AccountingPosting(
    AccountingDbContext database,
    IDocumentNumbering numbering,
    ILegalEntityDirectory legalEntities,
    IHttpContextAccessor httpContextAccessor,
    IServiceProvider services) : IAccountingPosting
{
    public async Task<PostingResult> Post(PostingRequest request, CancellationToken cancellationToken)
    {
        var session = httpContextAccessor.HttpContext?.User.Session()
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The posting contract requires an active request.");

        var tenantId = session.RequiredTenantId;
        var idempotencyKey = (request.IdempotencyKey ?? "").Trim();

        if (idempotencyKey.Length is 0 or > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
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
                "ACCOUNTING_POSTING_REQUEST_INVALID",
                "A source document, an event type, and a legal entity are required.");
        }

        var replay = await FindReplayAsync(database, tenantId, idempotencyKey, sourceType, sourceId, cancellationToken);

        if (replay is not null)
        {
            return new PostingResult(replay.Id, replay.Number);
        }

        var entity = await legalEntities.Get(request.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(request.Currency, "currency");
        AccountingFormat.EnsureBaseCurrency(currency, entity.BaseCurrency);

        var period = await JournalEntriesEndpoints.FindPeriodAsync(
            database,
            tenantId,
            request.LegalEntityId,
            request.EffectiveDate,
            cancellationToken);

        if (period is null || period.Status != "open")
        {
            throw new Rejection(
                "ACCOUNTING_PERIOD_CLOSED",
                "No open fiscal period covers the effective date.",
                new Dictionary<string, string> { ["effectiveDate"] = request.EffectiveDate.ToString("yyyy-MM-dd") });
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
                "ACCOUNTING_POSTING_RULE_MISSING",
                $"No active posting rule covers {eventType} for the legal entity.",
                new Dictionary<string, string> { ["eventType"] = eventType });

        if (rule.DebitAccountId is not { } debitAccountId || rule.CreditAccountId is not { } creditAccountId)
        {
            throw new Rejection(
                "ACCOUNTING_POSTING_RULE_MISSING",
                "The active posting rule does not carry a debit and credit account.");
        }

        var accountIds = new[] { debitAccountId, creditAccountId };
        var inactiveAccounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && accountIds.Contains(x.Id) && !x.IsActive)
            .Select(x => x.Code)
            .ToListAsync(cancellationToken);

        if (inactiveAccounts.Count > 0)
        {
            throw new Rejection(
                "ACCOUNTING_ACCOUNT_INACTIVE",
                "The posting rule references an inactive account.",
                new Dictionary<string, string> { ["accounts"] = string.Join(", ", inactiveAccounts) });
        }

        if (request.Amounts is not { Count: > 0 })
        {
            throw new Rejection(
                "ACCOUNTING_POSTING_AMOUNT_MISSING",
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
                    "ACCOUNTING_POSTING_AMOUNT_MISSING",
                    "A posting amount may not be null.");
            }

            var value = AccountingFormat.RoundMoney(amount.Amount);

            if (value <= 0)
            {
                throw new Rejection(
                    "ACCOUNTING_AMOUNT_SIGN_INVALID",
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
                Currency = currency,
                Description = AccountingFormat.TrimTo(description, 256),
                Dimensions = AccountingJson.SerializeDimensions(request.Dimensions),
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
                Currency = currency,
                Description = AccountingFormat.TrimTo(description, 256),
                Dimensions = AccountingJson.SerializeDimensions(request.Dimensions),
            });

            totalDebit += value;
            totalCredit += value;
        }

        totalDebit = AccountingFormat.RoundMoney(totalDebit);
        totalCredit = AccountingFormat.RoundMoney(totalCredit);

        if (totalDebit != totalCredit || totalDebit == 0)
        {
            throw new Rejection(
                "ACCOUNTING_UNBALANCED",
                "The generated journal entry does not balance.",
                new Dictionary<string, string>
                {
                    ["totalDebit"] = totalDebit.ToString("0.0000"),
                    ["totalCredit"] = totalCredit.ToString("0.0000"),
                });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var raced = await FindReplayAsync(database, tenantId, idempotencyKey, sourceType, sourceId, cancellationToken);

        if (raced is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new PostingResult(raced.Id, raced.Number);
        }

        var lockedPeriod = await AccountingPeriods.LockByIdAsync(
            database,
            tenantId,
            period.Id,
            cancellationToken);

        if (lockedPeriod is null || lockedPeriod.Status != "open")
        {
            throw new Rejection(
                "ACCOUNTING_PERIOD_CLOSED",
                "The fiscal period closed while the posting was processed.",
                new Dictionary<string, string> { ["effectiveDate"] = request.EffectiveDate.ToString("yyyy-MM-dd") });
        }

        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Accounting", "journal_entry", request.LegalEntityId),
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
            Currency = currency,
            CorrelationId = AccountingRequestContext.CorrelationId(httpContextAccessor),
            IdempotencyKey = idempotencyKey,
            PostedAt = now,
            PostedByUserId = session.UserId,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        database.JournalEntries.Add(entry);
        database.JournalLines.AddRange(lines);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                    source = new { module = sourceModule, documentType = sourceType, documentId = sourceId },
                    entry.EventType,
                    entry.EntryDate,
                    entry.Currency,
                    totalDebit,
                    totalCredit,
                    postingRuleVersion = rule.Version,
                    occurredAt = now,
                },
                now,
                AccountingRequestContext.CorrelationId(httpContextAccessor)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var duplicate = await FindReplayAsync(
                database,
                tenantId,
                idempotencyKey,
                sourceType,
                sourceId,
                cancellationToken);

            if (duplicate is not null)
            {
                return new PostingResult(duplicate.Id, duplicate.Number);
            }

            throw new Rejection(
                "ACCOUNTING_POSTING_CONFLICT",
                "The source document was posted concurrently under another identity.");
        }

        await AccountingAudit.AppendAsync(
            services,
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
                    postingRuleVersion = rule.Version,
                }),
            cancellationToken);

        return new PostingResult(entry.Id, entry.Number);
    }

    private static async Task<JournalEntry?> FindReplayAsync(
        AccountingDbContext database,
        Guid tenantId,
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
            if (byKey.SourceType != sourceType || byKey.SourceId != sourceId)
            {
                throw new Rejection(
                    "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
                    "The idempotency key already posted a different source document.",
                    new Dictionary<string, string> { ["IdempotencyKey"] = "Already used." });
            }

            return byKey;
        }

        return await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.SourceType == sourceType && x.SourceId == sourceId,
                cancellationToken);
    }
}
