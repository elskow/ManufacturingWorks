using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record SubledgerPostContext(
    Guid TenantId,
    Guid UserId,
    string IdempotencyKey,
    string CorrelationId,
    DateTimeOffset Now,
    LegalEntitySnapshot Entity,
    FxConversion? Fx);

internal sealed record SubledgerPostOutcome<TView>(
    JournalEntry Journal,
    int Version,
    object AuditAfter,
    TView View);

internal sealed record SubledgerPostConfig<TDocument, TView>(
    Guid DocumentId,
    string[] SourceTypes,
    string NotFoundMessage,
    string AlreadyPostedMessage,
    string ConcurrencyMessage,
    string ConflictMessage,
    string AuditAction,
    string AuditEntityType,
    Func<AccountingDbContext, Guid, Guid, CancellationToken, Task<TDocument?>> FindReadOnlyAsync,
    Func<AccountingDbContext, Guid, Guid, CancellationToken, Task<TDocument?>> LockAsync,
    Func<TDocument, Guid> GetLegalEntityId,
    Func<TDocument, string> GetStatus,
    Func<TDocument, int> GetVersion,
    Func<TDocument, Guid?> GetJournalEntryId,
    Func<TDocument, string> GetCurrency,
    Func<TDocument, DateOnly> GetPostingDate,
    Func<AccountingDbContext, TDocument, CancellationToken, Task<TView>> BuildViewAsync,
    Func<TDocument, SubledgerPostContext, CancellationToken, Task<SubledgerPostOutcome<TView>>> ExecuteAsync)
    where TDocument : class;

internal static class SubledgerPostingWorkflow
{
    internal static async Task<IResult> PostAsync<TDocument, TView>(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        SubledgerPostConfig<TDocument, TView> config,
        CancellationToken cancellationToken)
        where TDocument : class
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;

        var existingJournal = await Subledger.FindJournalAsync(
            database,
            tenantId,
            idempotencyKey,
            cancellationToken);

        if (existingJournal is not null)
        {
            Subledger.EnsureJournalSource(existingJournal, config.DocumentId, config.SourceTypes);

            var existingDoc = await config.FindReadOnlyAsync(
                database,
                tenantId,
                config.DocumentId,
                cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, config.NotFoundMessage);

            if (config.GetStatus(existingDoc) != SubledgerStatuses.Draft)
            {
                await scopeAuthorizer.Demand(
                    AccountingPermissions.LedgerPost,
                    config.GetLegalEntityId(existingDoc),
                    cancellationToken);

                return Results.Ok(await config.BuildViewAsync(database, existingDoc, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var document = await config.LockAsync(
            database,
            tenantId,
            config.DocumentId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, config.NotFoundMessage);

        var legalEntityId = config.GetLegalEntityId(document);

        await scopeAuthorizer.Demand(
            AccountingPermissions.LedgerPost,
            legalEntityId,
            cancellationToken);

        var status = config.GetStatus(document);

        if (status != SubledgerStatuses.Draft)
        {
            var replayedJournal = existingJournal ?? await Subledger.FindJournalAsync(
                database,
                tenantId,
                idempotencyKey,
                cancellationToken);

            if (replayedJournal is not null && config.GetJournalEntryId(document) == replayedJournal.Id)
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(await config.BuildViewAsync(database, document, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE,
                config.AlreadyPostedMessage,
                "status",
                status);
        }

        request.RequireVersion(config.GetVersion(document));

        var entity = await Subledger.RequireActiveEntityAsync(
            legalEntities,
            legalEntityId,
            cancellationToken);

        var fx = await Subledger.ResolveFxAsync(
            fxRates,
            tenantId,
            config.GetCurrency(document),
            entity.BaseCurrency,
            config.GetPostingDate(document),
            cancellationToken);

        var context = new SubledgerPostContext(
            tenantId,
            session.UserId,
            idempotencyKey,
            correlationId,
            now,
            entity,
            fx);

        var outcome = await config.ExecuteAsync(document, context, cancellationToken);

        try
        {
            await Subledger.CommitAsync(
                database,
                transaction,
                config.ConcurrencyMessage,
                cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var current = await config.FindReadOnlyAsync(
                database,
                tenantId,
                config.DocumentId,
                cancellationToken);

            if (current is not null && config.GetStatus(current) != SubledgerStatuses.Draft)
            {
                return Results.Ok(await config.BuildViewAsync(database, current, cancellationToken));
            }

            throw new Rejection(RejectionCodes.ACCOUNTING_POSTING_CONFLICT, config.ConflictMessage);
        }

        await Subledger.AuditJournalAsync(auditTrail, outcome.Journal, cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                config.AuditAction,
                config.AuditEntityType,
                config.DocumentId,
                legalEntityId,
                new { status = SubledgerStatuses.Draft },
                outcome.AuditAfter),
            cancellationToken);

        httpContext.SetVersionHeader(outcome.Version);
        return Results.Ok(outcome.View);
    }
}
