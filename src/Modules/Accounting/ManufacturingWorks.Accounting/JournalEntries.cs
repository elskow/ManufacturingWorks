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

internal static class JournalEntriesEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? fiscalPeriodId,
        string? status,
        Guid? sourceDocumentId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = AccountingRequest.Limit(request);
        var cursor = AccountingRequest.JournalCursorValue(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var query = database.JournalEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (fiscalPeriodId is { } period)
        {
            query = query.Where(x => x.FiscalPeriodId == period);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!JournalStatuses.All.Contains(status))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "status is not a journal status.",
                    new Dictionary<string, string> { ["status"] = "draft, posted, reversed, or reversal." });
            }

            query = query.Where(x => x.Status == status);
        }

        if (sourceDocumentId is { } source)
        {
            query = query.Where(x => x.SourceId == source);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.CreatedAt > after.CreatedAt
                || (x.CreatedAt == after.CreatedAt && x.Id > after.Id));
        }

        var (rows, hasMore) = await AccountingPaging.PageAsync(
            query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodeJournalCursor(rows[^1].CreatedAt, rows[^1].Id)
                : null,
            hasMore);

        var views = await JournalEntryViews.BuildManyAsync(database, rows, cancellationToken);

        return Results.Ok(new PageView<JournalEntryView>(views, page));
    }

    internal static async Task<IResult> Create(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        JournalEntryCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.JournalManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        if (body.EntryDate == default)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "entryDate is required.",
                new Dictionary<string, string> { ["entryDate"] = "Required." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");
        AccountingFormat.EnsureBaseCurrency(currency, entity.BaseCurrency);

        var reason = (body.Reason ?? "").Trim();

        if (reason.Length is 0 or > 512)
        {
            throw new Rejection(
                "ACCOUNTING_REASON_REQUIRED",
                "A manual journal requires a reason of at most 512 characters.",
                new Dictionary<string, string> { ["reason"] = "Required, at most 512 characters." });
        }

        if (body.Lines is not { Count: >= 2 })
        {
            throw new Rejection(
                "ACCOUNTING_UNBALANCED",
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
                "ACCOUNTING_PERIOD_CLOSED",
                "No open fiscal period covers the entry date.",
                new Dictionary<string, string> { ["entryDate"] = body.EntryDate.ToString("yyyy-MM-dd") });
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
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A journal line may not be null.",
                    new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });
            }

            var accountCode = (line.AccountCode ?? "").Trim().ToUpperInvariant();

            if (accountCode.Length == 0 || !accounts.TryGetValue(accountCode, out var account))
            {
                throw new Rejection(
                    "ACCOUNTING_ACCOUNT_MISSING",
                    "No account matches the line account code for the legal entity.",
                    new Dictionary<string, string> { [$"lines[{index}].accountCode"] = "A configured account code." });
            }

            if (!account.IsActive)
            {
                throw new Rejection(
                    "ACCOUNTING_ACCOUNT_INACTIVE",
                    $"Account {accountCode} is inactive.",
                    new Dictionary<string, string> { [$"lines[{index}].accountCode"] = "Active." });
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
                    "ACCOUNTING_ENTRY_DIRECTION_INVALID",
                    "A line carries either a debit or a credit, never both and never neither.",
                    new Dictionary<string, string> { [$"lines[{index}]"] = "Exactly one of debit or credit." });
            }

            var description = (line.Description ?? "").Trim();

            if (description.Length > 256)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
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
                Dimensions = AccountingJson.SerializeDimensions(line.Dimensions),
            });
        }

        totalDebit = AccountingFormat.RoundMoney(totalDebit);
        totalCredit = AccountingFormat.RoundMoney(totalCredit);

        if (totalDebit != totalCredit || totalDebit == 0)
        {
            throw new Rejection(
                "ACCOUNTING_UNBALANCED",
                "Total debits must equal total credits before a journal is stored.",
                new Dictionary<string, string>
                {
                    ["totalDebit"] = totalDebit.ToString("0.0000"),
                    ["totalCredit"] = totalCredit.ToString("0.0000"),
                });
        }

        var number = (await numbering.Allocate(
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
            Currency = currency,
            CorrelationId = AccountingRequestContext.CorrelationId(httpContextAccessor),
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        database.JournalEntries.Add(entry);
        database.JournalLines.AddRange(lines);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            throw new Rejection(
                "ACCOUNTING_JOURNAL_NUMBER_CONFLICT",
                "The journal number was allocated to another entry.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.journal.create",
                "JournalEntry",
                entry.Id,
                entry.LegalEntityId,
                null,
                new { entry.Number, entry.EntryDate, entry.Currency, entry.Reason, totalDebit, totalCredit }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{entry.Version}\"";
        var view = await JournalEntryViews.BuildOneAsync(database, entry, cancellationToken);

        return Results.Created($"/api/v1/journal-entries/{entry.Id}", view);
    }

    internal static async Task<IResult> Get(
        Guid journalEntryId,
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);

        var entry = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == session.RequiredTenantId && x.Id == journalEntryId,
                cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No journal entry matches the identifier.");

        httpContext.Response.Headers.ETag = $"\"{entry.Version}\"";
        return Results.Ok(await JournalEntryViews.BuildOneAsync(database, entry, cancellationToken));
    }

    internal static async Task<IResult> Post(
        Guid journalEntryId,
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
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
        var idempotencyKey = AccountingRequest.IdempotencyKey(request);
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
                    "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
                    "The Idempotency-Key already posted another journal entry.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            httpContext.Response.Headers.ETag = $"\"{existingByKey.Version}\"";
            return Results.Ok(await JournalEntryViews.BuildOneAsync(database, existingByKey, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var entry = await LockEntryAsync(database, tenantId, journalEntryId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No journal entry matches the identifier.");

        if (entry.Status == JournalStatuses.Posted)
        {
            if (entry.IdempotencyKey == idempotencyKey)
            {
                await transaction.CommitAsync(cancellationToken);
                httpContext.Response.Headers.ETag = $"\"{entry.Version}\"";
                return Results.Ok(await JournalEntryViews.BuildOneAsync(database, entry, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_ENTRY_IMMUTABLE",
                "The journal entry is already posted and cannot be posted again.",
                new Dictionary<string, string> { ["status"] = entry.Status });
        }

        if (entry.Status != JournalStatuses.Draft)
        {
            throw new Rejection(
                "ACCOUNTING_ENTRY_IMMUTABLE",
                "Only a draft journal entry can be posted.",
                new Dictionary<string, string> { ["status"] = entry.Status });
        }

        AccountingRequest.RequireVersion(request, entry.Version);

        if (entry.SourceType == "manual_journal" && entry.CreatedByUserId == session.UserId)
        {
            throw new Rejection(
                "ACCOUNTING_MANUAL_JOURNAL_SELF_POST",
                "A manual journal is posted by a user other than its author.",
                new Dictionary<string, string> { ["createdByUserId"] = entry.CreatedByUserId.ToString() });
        }

        if (string.IsNullOrWhiteSpace(entry.Reason))
        {
            throw new Rejection(
                "ACCOUNTING_REASON_REQUIRED",
                "A manual journal requires a reason before posting.",
                new Dictionary<string, string> { ["reason"] = "Required." });
        }

        var period = await AccountingPeriods.LockByIdAsync(
            database,
            tenantId,
            entry.FiscalPeriodId,
            cancellationToken);

        if (period is null || period.Status != "open")
        {
            throw new Rejection(
                "ACCOUNTING_PERIOD_CLOSED",
                "The fiscal period of the entry is closed.",
                new Dictionary<string, string> { ["entryDate"] = entry.EntryDate.ToString("yyyy-MM-dd") });
        }

        var entity = await legalEntities.Get(entry.LegalEntityId, cancellationToken);
        AccountingFormat.EnsureBaseCurrency(entry.Currency, entity.BaseCurrency);

        var lines = await database.JournalLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.JournalEntryId == entry.Id)
            .ToListAsync(cancellationToken);

        if (lines.Count < 2)
        {
            throw new Rejection("ACCOUNTING_UNBALANCED", "A posted journal entry requires at least two lines.");
        }

        var accountIds = lines.Select(x => x.AccountId).Distinct().ToList();
        var inactiveAccounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && accountIds.Contains(x.Id) && !x.IsActive)
            .Select(x => x.Code)
            .ToListAsync(cancellationToken);

        if (inactiveAccounts.Count > 0)
        {
            throw new Rejection(
                "ACCOUNTING_ACCOUNT_INACTIVE",
                "A journal line references an inactive account.",
                new Dictionary<string, string> { ["accounts"] = string.Join(", ", inactiveAccounts) });
        }

        var totalDebit = AccountingFormat.RoundMoney(lines.Sum(x => x.Debit));
        var totalCredit = AccountingFormat.RoundMoney(lines.Sum(x => x.Credit));

        if (totalDebit != totalCredit || totalDebit == 0)
        {
            throw new Rejection(
                "ACCOUNTING_UNBALANCED",
                "Total debits must equal total credits before a journal is posted.",
                new Dictionary<string, string>
                {
                    ["totalDebit"] = totalDebit.ToString("0.0000"),
                    ["totalCredit"] = totalCredit.ToString("0.0000"),
                });
        }

        var posted = entry with
        {
            Status = JournalStatuses.Posted,
            PostedAt = now,
            PostedByUserId = session.UserId,
            IdempotencyKey = idempotencyKey,
            Version = entry.Version + 1,
        };

        database.Entry(entry).CurrentValues.SetValues(posted);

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
                    entry.SourceModule,
                    entry.SourceType,
                    entry.SourceId,
                    entry.EventType,
                    entry.EntryDate,
                    entry.Currency,
                    totalDebit,
                    totalCredit,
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

            var duplicate = await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (duplicate is not null && duplicate.Id == journalEntryId)
            {
                httpContext.Response.Headers.ETag = $"\"{duplicate.Version}\"";
                return Results.Ok(await JournalEntryViews.BuildOneAsync(database, duplicate, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
                "The Idempotency-Key already posted another journal entry.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.journal.post",
                "JournalEntry",
                entry.Id,
                entry.LegalEntityId,
                new { status = JournalStatuses.Draft },
                new { Number = entry.Number, totalDebit, totalCredit }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{posted.Version}\"";
        return Results.Ok(await JournalEntryViews.BuildOneAsync(database, posted, cancellationToken));
    }

    internal static async Task<IResult> Reverse(
        Guid journalEntryId,
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        JournalEntryReversalRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.JournalPost);
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = AccountingRequest.IdempotencyKey(request);
        var now = DateTimeOffset.UtcNow;

        if (body.ReversalDate == default)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "reversalDate is required.",
                new Dictionary<string, string> { ["reversalDate"] = "Required." });
        }

        var reason = (body.Reason ?? "").Trim();

        if (reason.Length is 0 or > 512)
        {
            throw new Rejection(
                "ACCOUNTING_REASON_REQUIRED",
                "A reversal requires a reason of at most 512 characters.",
                new Dictionary<string, string> { ["reason"] = "Required, at most 512 characters." });
        }

        var existingByKey = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (existingByKey is not null)
        {
            if (existingByKey.ReversalOfEntryId != journalEntryId)
            {
                throw new Rejection(
                    "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
                    "The Idempotency-Key already posted another journal entry.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            httpContext.Response.Headers.ETag = $"\"{existingByKey.Version}\"";
            return Results.Ok(await JournalEntryViews.BuildOneAsync(database, existingByKey, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var original = await LockEntryAsync(database, tenantId, journalEntryId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No journal entry matches the identifier.");

        var existingReversal = await database.JournalEntries
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.journal_entries
                WHERE tenant_id = {tenantId}
                  AND reversal_of_entry_id = {journalEntryId}
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

        if (existingReversal is not null)
        {
            if (existingReversal.IdempotencyKey == idempotencyKey)
            {
                await transaction.CommitAsync(cancellationToken);
                httpContext.Response.Headers.ETag = $"\"{existingReversal.Version}\"";
                return Results.Ok(await JournalEntryViews.BuildOneAsync(database, existingReversal, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_POSTED_IMMUTABLE",
                "The journal entry is already reversed.",
                new Dictionary<string, string> { ["reversalId"] = existingReversal.Id.ToString() });
        }

        if (original.Status != JournalStatuses.Posted)
        {
            if (original.Status == JournalStatuses.Draft)
            {
                throw new Rejection(
                    "ACCOUNTING_ENTRY_NOT_POSTED",
                    "Only a posted journal entry can be reversed.",
                    new Dictionary<string, string> { ["status"] = original.Status });
            }

            throw new Rejection(
                "ACCOUNTING_POSTED_IMMUTABLE",
                "The journal entry is not in a reversible state.",
                new Dictionary<string, string> { ["status"] = original.Status });
        }

        AccountingRequest.RequireVersion(request, original.Version);

        var period = await AccountingPeriods.LockForDateAsync(
            database,
            tenantId,
            original.LegalEntityId,
            body.ReversalDate,
            cancellationToken);

        if (period is null || period.Status != "open")
        {
            throw new Rejection(
                "ACCOUNTING_PERIOD_CLOSED",
                "No open fiscal period covers the reversal date.",
                new Dictionary<string, string> { ["reversalDate"] = body.ReversalDate.ToString("yyyy-MM-dd") });
        }

        var entity = await legalEntities.Get(original.LegalEntityId, cancellationToken);
        AccountingFormat.EnsureBaseCurrency(original.Currency, entity.BaseCurrency);

        var originalLines = await database.JournalLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.JournalEntryId == original.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (originalLines.Count == 0)
        {
            throw new Rejection("ACCOUNTING_UNBALANCED", "The original entry carries no lines.");
        }

        var number = (await numbering.Allocate(
            new DocumentNumberRequest("Accounting", "journal_entry", original.LegalEntityId),
            cancellationToken)).Value;

        var reversalId = Guid.NewGuid();
        var reversal = new JournalEntry
        {
            Id = reversalId,
            TenantId = tenantId,
            LegalEntityId = original.LegalEntityId,
            FiscalPeriodId = period.Id,
            Number = number,
            EntryDate = body.ReversalDate,
            SourceModule = "Accounting",
            SourceType = "journal_entry",
            SourceId = original.Id,
            EventType = "journal_reversal",
            Description = reason,
            Reason = reason,
            Status = JournalStatuses.Reversal,
            ReversalOfEntryId = original.Id,
            PostingRuleVersion = original.PostingRuleVersion,
            Currency = original.Currency,
            CorrelationId = AccountingRequestContext.CorrelationId(httpContextAccessor),
            IdempotencyKey = idempotencyKey,
            PostedAt = now,
            PostedByUserId = session.UserId,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var reversalLines = originalLines.Select(line => new JournalLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            JournalEntryId = reversalId,
            LineNo = line.LineNo,
            AccountId = line.AccountId,
            Debit = line.Credit,
            Credit = line.Debit,
            Currency = line.Currency,
            Description = line.Description,
            Dimensions = line.Dimensions,
        }).ToList();

        var reversed = original with
        {
            Status = JournalStatuses.Reversed,
            Version = original.Version + 1,
        };

        database.Entry(original).CurrentValues.SetValues(reversed);
        database.JournalEntries.Add(reversal);
        database.JournalLines.AddRange(reversalLines);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "JournalEntryReversed",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = original.LegalEntityId,
                    journalEntryId = original.Id,
                    documentNumber = original.Number,
                    reversalEntryId = reversal.Id,
                    reversalNumber = reversal.Number,
                    reason,
                    reversalDate = body.ReversalDate,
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

            var duplicate = await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (duplicate is not null && duplicate.ReversalOfEntryId == journalEntryId)
            {
                httpContext.Response.Headers.ETag = $"\"{duplicate.Version}\"";
                return Results.Ok(await JournalEntryViews.BuildOneAsync(database, duplicate, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
                "The Idempotency-Key already posted another journal entry.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.journal.reverse",
                "JournalEntry",
                original.Id,
                original.LegalEntityId,
                new { status = JournalStatuses.Posted },
                new { reversalEntryId = reversal.Id, reversalNumber = reversal.Number, reason }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{reversal.Version}\"";
        return Results.Ok(await JournalEntryViews.BuildOneAsync(database, reversal, cancellationToken));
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

internal static class JournalEntryViews
{
    internal static async Task<JournalEntryView> BuildOneAsync(
        AccountingDbContext database,
        JournalEntry entry,
        CancellationToken cancellationToken)
    {
        var views = await BuildManyAsync(database, [entry], cancellationToken);
        return views[0];
    }

    internal static async Task<List<JournalEntryView>> BuildManyAsync(
        AccountingDbContext database,
        IReadOnlyList<JournalEntry> entries,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var tenantId = entries[0].TenantId;
        var entryIds = entries.Select(x => x.Id).ToList();

        var lines = await database.JournalLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && entryIds.Contains(x.JournalEntryId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        var accountIds = lines.Select(x => x.AccountId).Distinct().ToList();
        var accounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);

        var byEntry = lines
            .GroupBy(x => x.JournalEntryId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var views = new List<JournalEntryView>(entries.Count);

        foreach (var entry in entries)
        {
            var entryLines = byEntry.GetValueOrDefault(entry.Id) ?? [];
            var totalDebit = AccountingFormat.RoundMoney(entryLines.Sum(x => x.Debit));
            var totalCredit = AccountingFormat.RoundMoney(entryLines.Sum(x => x.Credit));

            views.Add(new JournalEntryView(
                entry.Id,
                entry.LegalEntityId,
                entry.FiscalPeriodId,
                entry.Number,
                entry.Status,
                entry.PostingRuleVersion,
                new DocumentRefView(
                    entry.SourceModule,
                    entry.SourceType,
                    entry.SourceId,
                    null,
                    null),
                entry.EntryDate,
                entry.Currency,
                entry.Reason,
                entryLines.Select(line => new JournalLineView(
                    accounts.GetValueOrDefault(line.AccountId, ""),
                    AccountingFormat.Money(line.Debit, line.Currency),
                    AccountingFormat.Money(line.Credit, line.Currency),
                    AccountingJson.DeserializeDimensions(line.Dimensions),
                    line.Description)).ToList(),
                AccountingFormat.Money(totalDebit, entry.Currency),
                AccountingFormat.Money(totalCredit, entry.Currency),
                entry.ReversalOfEntryId,
                entry.CorrelationId,
                entry.PostedAt,
                entry.Version));
        }

        return views;
    }
}
