using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class TaxInvoicesEndpoints
{
    internal static async Task<IResult> Issue(
        Guid customerInvoiceId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities, IBusinessPartnerDirectory partners, ICustomerCreditSettings customerCreditSettings,
        ITaxRegistrationDirectory taxRegistrations, IDocumentNumbering numbering, IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor, ClaimsPrincipal principal, HttpRequest request,
        HttpContext httpContext, TaxInvoiceIssueRequest? body, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;
        var requestFingerprint = Subledger.RequestFingerprint(new { CustomerInvoiceId = customerInvoiceId, TransactionCode = body?.TransactionCode, IssueDate = body?.IssueDate });

        if (await ReplayIssueAsync(
            database, scopeAuthorizer, tenantId, idempotencyKey, requestFingerprint, customerInvoiceId, httpContext, true, cancellationToken) is { } replay)
        {
            return replay;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockCustomerInvoiceAsync(database, tenantId, customerInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, invoice.LegalEntityId, cancellationToken);

        if (await ReplayIssueAsync(
            database, scopeAuthorizer, tenantId, idempotencyKey, requestFingerprint, customerInvoiceId, httpContext, true, cancellationToken) is { } raced)
        {
            return raced;
        }

        if (invoice.Status is not (SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid or SubledgerStatuses.Paid))
        {
            throw new Rejection(TaxInvoiceRejectionCodes.InvoiceInvalid, "A tax invoice can be issued only for a posted, partially paid, or paid customer invoice.", "status", invoice.Status);
        }

        var activeExists = await database.TaxInvoices
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.CustomerInvoiceId == invoice.Id
                    && x.Status == TaxInvoiceStatuses.Issued,
                cancellationToken);

        if (activeExists)
        {
            throw new Rejection(TaxInvoiceRejectionCodes.ActiveExists, "The customer invoice already has an active tax invoice.", "customerInvoiceId", invoice.Id.ToString());
        }

        var entity = await Subledger.RequireActiveEntityForTenantAsync(legalEntities, tenantId, invoice.LegalEntityId, cancellationToken);

        var build = await TaxInvoiceWriter.BuildAsync(
            database, partners, customerCreditSettings, taxRegistrations, numbering, tenantId,
            session.UserId, now, invoice, entity, body?.TransactionCode, body?.IssueDate, null, null, cancellationToken);

        database.TaxInvoices.Add(build.Invoice);
        database.TaxInvoiceLines.AddRange(build.Lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.TaxInvoiceIssue,
            requestFingerprint,
            build.Invoice.Id,
            now);
        AddIssuedOutbox(database, build.Invoice, now, correlationId);

        try
        {
            await Subledger.CommitAsync(database, transaction, "The tax invoice changed while the request was processed.", cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            if (await ReplayIssueAsync(
                database, scopeAuthorizer, tenantId, idempotencyKey, requestFingerprint, customerInvoiceId, httpContext, false, cancellationToken) is { } replayed)
            {
                return replayed;
            }

            var nowActive = await database.TaxInvoices
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.CustomerInvoiceId == customerInvoiceId
                        && x.Status == TaxInvoiceStatuses.Issued,
                    cancellationToken);

            if (nowActive)
            {
                throw new Rejection(TaxInvoiceRejectionCodes.ActiveExists, "The customer invoice already has an active tax invoice.", "customerInvoiceId", customerInvoiceId.ToString());
            }

            throw new Rejection(RejectionCodes.ACCOUNTING_POSTING_CONFLICT, "The tax invoice was issued concurrently under another identity.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.tax_invoice.issue",
                "TaxInvoice",
                build.Invoice.Id,
                build.Invoice.LegalEntityId,
                null,
                new
                {
                    build.Invoice.Number, build.Invoice.CustomerInvoiceId, build.Invoice.CustomerInvoiceNumber,
                    build.Invoice.CustomerId, build.Invoice.IssueDate, build.Invoice.TransactionCode,
                    build.Invoice.Currency, build.Invoice.NetAmount, build.Invoice.TaxAmount,
                    build.Invoice.GrossAmount, build.Invoice.Status
                }),
            cancellationToken);

        httpContext.SetVersionHeader(build.Invoice.Version);
        return Results.Created(
            $"/api/v1/tax-invoices/{build.Invoice.Id}",
            await ViewAsync(database, build.Invoice, cancellationToken));
    }
}
