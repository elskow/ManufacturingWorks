using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class JournalEntriesEndpoints
{
    internal static async Task<IResult> Reverse(
        Guid journalEntryId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IUserDirectory users,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        JournalEntryReversalRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;

        if (body.ReversalDate == default)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "reversalDate is required.",
                new Dictionary<string, string> { ["reversalDate"] = "Required." });
        }

        var reason = (body.Reason ?? "").Trim();

        if (reason.Length is 0 or > 512)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_REASON_REQUIRED,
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
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key already posted another journal entry.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, existingByKey.LegalEntityId, cancellationToken);

            httpContext.SetVersionHeader(existingByKey.Version);
            return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, existingByKey, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var original = await LockEntryAsync(database, tenantId, journalEntryId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No journal entry matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, original.LegalEntityId, cancellationToken);

        var existingReversal = await database.JournalEntries
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.journal_entries
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {original.LegalEntityId}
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
                httpContext.SetVersionHeader(existingReversal.Version);
                return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, existingReversal, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTED_IMMUTABLE,
                "The journal entry is already reversed.",
                new Dictionary<string, string> { ["reversalId"] = existingReversal.Id.ToString() });
        }

        if (original.Status != JournalStatuses.Posted)
        {
            if (original.Status == JournalStatuses.Draft)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ENTRY_NOT_POSTED,
                    "Only a posted journal entry can be reversed.",
                    new Dictionary<string, string> { ["status"] = original.Status });
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTED_IMMUTABLE,
                "The journal entry is not in a reversible state.",
                new Dictionary<string, string> { ["status"] = original.Status });
        }

        if (original.SourceModule != "Accounting" || original.SourceType != "manual_journal")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTED_IMMUTABLE,
                "Only a manual journal entry can be reversed directly; system-generated entries are corrected through their source document.",
                new Dictionary<string, string>
                {
                    ["sourceModule"] = original.SourceModule,
                    ["sourceType"] = original.SourceType
                });
        }

        request.RequireVersion(original.Version);

        var period = await AccountingPeriods.LockForDateAsync(
            database,
            tenantId,
            original.LegalEntityId,
            body.ReversalDate,
            cancellationToken);

        if (period is null || period.Status != "open")
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PERIOD_CLOSED,
                "No open fiscal period covers the reversal date.",
                new Dictionary<string, string> { ["reversalDate"] = body.ReversalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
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
            throw new Rejection(RejectionCodes.ACCOUNTING_UNBALANCED, "The original entry carries no lines.");
        }

        var number = (await FinancialNumbering.AllocateAsync(database, numbering,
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
            Status = JournalStatuses.Posted,
            ReversalOfEntryId = original.Id,
            PostingRuleVersion = original.PostingRuleVersion ?? JournalWriter.RulesVersion,
            SourceDeliveryId = original.SourceDeliveryId,
            MatchReferenceId = original.MatchReferenceId,
            Currency = original.Currency,
            CorrelationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext),
            IdempotencyKey = idempotencyKey,
            PostedAt = now,
            PostedByUserId = session.UserId,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1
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
            Dimensions = line.Dimensions
        }).ToList();

        database.JournalEntries.Add(reversal);
        database.JournalLines.AddRange(reversalLines);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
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
                    postingRuleVersion = reversal.PostingRuleVersion,
                    sourceDeliveryId = reversal.SourceDeliveryId,
                    reason,
                    reversalDate = body.ReversalDate,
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

            if (duplicate is not null
                && duplicate.LegalEntityId == original.LegalEntityId
                && duplicate.ReversalOfEntryId == journalEntryId)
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
                "accounting.journal.reverse",
                "JournalEntry",
                original.Id,
                original.LegalEntityId,
                new { status = JournalStatuses.Posted },
                new { reversalEntryId = reversal.Id, reversalNumber = reversal.Number, reason }),
            cancellationToken);

        httpContext.SetVersionHeader(reversal.Version);
        return Results.Ok(await JournalEntryViews.BuildOneAsync(database, users, reversal, cancellationToken));
    }

}
