using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class TaxInvoicesEndpoints
{
    internal static async Task<IResult> Replace(
        Guid taxInvoiceId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities, IBusinessPartnerDirectory partners, ICustomerCreditSettings customerCreditSettings,
        ITaxRegistrationDirectory taxRegistrations, IDocumentNumbering numbering, IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor, ClaimsPrincipal principal, HttpRequest request,
        HttpContext httpContext, TaxInvoiceReplaceRequest? body, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;
        var requestFingerprint = Subledger.RequestFingerprint(new { TaxInvoiceId = taxInvoiceId, Reason = body?.Reason, TransactionCode = body?.TransactionCode, IssueDate = body?.IssueDate });

        if (await ReplayReplaceAsync(
            database, scopeAuthorizer, tenantId, idempotencyKey, requestFingerprint, taxInvoiceId, httpContext, true, cancellationToken) is { } replay)
        {
            return replay;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var original = await Subledger.LockTaxInvoiceAsync(database, tenantId, taxInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, original.LegalEntityId, cancellationToken);

        if (await ReplayReplaceAsync(
            database, scopeAuthorizer, tenantId, idempotencyKey, requestFingerprint, taxInvoiceId, httpContext, true, cancellationToken) is { } raced)
        {
            return raced;
        }

        request.RequireVersion(original.Version);

        if (original.Status != TaxInvoiceStatuses.Issued)
        {
            throw new Rejection(TaxInvoiceRejectionCodes.StatusInvalid, "Only an issued tax invoice can be replaced.", "status", original.Status);
        }

        var reason = RequireReason(body?.Reason);
        var sourceInvoice = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == original.CustomerInvoiceId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No source customer invoice matches the tax invoice.");

        if (sourceInvoice.Status is not (SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid or SubledgerStatuses.Paid))
        {
            throw new Rejection(TaxInvoiceRejectionCodes.InvoiceInvalid, "A tax invoice can be replaced only for a posted, partially paid, or paid customer invoice.", "status", sourceInvoice.Status);
        }

        var entity = await Subledger.RequireActiveEntityForTenantAsync(legalEntities, tenantId, original.LegalEntityId, cancellationToken);

        var transactionCode = body?.TransactionCode is { } suppliedCode && !string.IsNullOrWhiteSpace(suppliedCode)
            ? suppliedCode.Trim()
            : original.TransactionCode;
        var build = await TaxInvoiceWriter.BuildAsync(
            database, partners, customerCreditSettings, taxRegistrations, numbering, tenantId,
            session.UserId, now, sourceInvoice, entity, transactionCode, body?.IssueDate ?? original.IssueDate,
            original.Id, reason, cancellationToken);

        var replacement = build.Invoice;
        var updatedOriginal = original with
        {
            Status = TaxInvoiceStatuses.Replaced,
            ReplacedByTaxInvoiceId = replacement.Id,
            ReplacementReason = reason,
            ReplacedAt = now,
            ReplacedByUserId = session.UserId,
            Version = original.Version + 1
        };

        database.Entry(original).CurrentValues.SetValues(updatedOriginal);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            database.TaxInvoices.Add(replacement);
            database.TaxInvoiceLines.AddRange(build.Lines);
            Subledger.AddIdempotencyKey(
                database,
                tenantId,
                idempotencyKey,
                SubledgerOperations.TaxInvoiceReplace,
                requestFingerprint,
                replacement.Id,
                now);
            AddIssuedOutbox(database, replacement, now, correlationId);
            await database.SaveChangesAsync(cancellationToken);
            await Subledger.CommitAsync(database, transaction, "The tax invoice changed while the request was processed.", cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The tax invoice changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            if (await ReplayReplaceAsync(
                database, scopeAuthorizer, tenantId, idempotencyKey, requestFingerprint, taxInvoiceId, httpContext, false, cancellationToken) is { } replayed)
            {
                return replayed;
            }

            throw new Rejection(RejectionCodes.ACCOUNTING_POSTING_CONFLICT, "The tax invoice replacement was processed concurrently under another identity.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.tax_invoice.replace",
                "TaxInvoice",
                replacement.Id,
                replacement.LegalEntityId,
                new { replacedTaxInvoiceId = original.Id, originalNumber = original.Number, originalStatus = original.Status },
                new
                {
                    replacement.Number, replacement.CustomerInvoiceId, replacement.IssueDate,
                    replacement.TransactionCode, replacement.Status, replacement.ReplacesTaxInvoiceId,
                    replacement.ReplacementReason, originalNumber = updatedOriginal.Number,
                    originalStatus = updatedOriginal.Status
                }),
            cancellationToken);

        httpContext.SetVersionHeader(replacement.Version);
        return Results.Created(
            $"/api/v1/tax-invoices/{replacement.Id}",
            await ViewAsync(database, replacement, cancellationToken));
    }
}
