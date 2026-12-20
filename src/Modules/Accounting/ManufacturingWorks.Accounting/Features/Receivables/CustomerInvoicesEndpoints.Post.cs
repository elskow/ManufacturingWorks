using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ContractCreditExposure = ManufacturingWorks.Contracts.Accounting.CreditExposure;
using ContractCustomerInvoiceRequest = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest;
using ContractCustomerInvoiceResult = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceResult;
using ContractICreditExposureReader = ManufacturingWorks.Contracts.Accounting.ICreditExposureReader;
using ContractICustomerInvoicing = ManufacturingWorks.Contracts.Accounting.ICustomerInvoicing;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerInvoicesEndpoints
{
    internal static async Task<IResult> Post(
        Guid customerInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;

        var existingJournal = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (existingJournal is not null
            && (!string.Equals(existingJournal.SourceType, SubledgerDocuments.CustomerInvoice, StringComparison.Ordinal)
                || existingJournal.SourceId != customerInvoiceId))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key already posted another source document.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        if (existingJournal is not null)
        {
            var postedInvoice = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == customerInvoiceId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches the identifier.");

            if (postedInvoice.Status != SubledgerStatuses.Draft)
            {
                await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, postedInvoice.LegalEntityId, cancellationToken);

                return Results.Ok(await ViewAsync(database, postedInvoice, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockCustomerInvoiceAsync(database, tenantId, customerInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, invoice.LegalEntityId, cancellationToken);

        if (invoice.Status != SubledgerStatuses.Draft)
        {
            var replayedJournal = existingJournal ?? await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (replayedJournal is not null && invoice.JournalEntryId == replayedJournal.Id)
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(await ViewAsync(database, invoice, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE,
                "The customer invoice is already posted.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        request.RequireVersion(invoice.Version);

        var entity = await legalEntities.Get(invoice.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var fx = await Subledger.ResolveFxAsync(fxRates, tenantId, invoice.Currency, entity.BaseCurrency, invoice.InvoiceDate, cancellationToken);

        var lines = await database.CustomerInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CustomerInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (lines.Count == 0)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_UNBALANCED, "The customer invoice carries no lines.");
        }

        var result = await CustomerInvoicePosting.PostLockedAsync(
            database,
            numbering,
            invoice,
            lines,
            tenantId,
            session.UserId,
            correlationId,
            idempotencyKey,
            now,
            cancellationToken,
            fx: fx);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The customer invoice changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var current = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == customerInvoiceId,
                    cancellationToken);

            if (current is not null && current.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, current, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The customer invoice was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(auditTrail, result.Journal.Entry, cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.customer_invoice.post",
                "CustomerInvoice",
                invoice.Id,
                invoice.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    invoice.Number,
                    status = result.Invoice.Status,
                    result.Invoice.OpenAmount,
                    journalEntryId = result.Journal.Entry.Id,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(result.Invoice.Version);
        return Results.Ok(await ViewAsync(database, result.Invoice, cancellationToken));
    }
}
