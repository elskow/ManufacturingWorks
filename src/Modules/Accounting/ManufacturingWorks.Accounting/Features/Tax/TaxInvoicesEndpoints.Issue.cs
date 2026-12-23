using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class TaxInvoicesEndpoints
{
    internal static async Task<IResult> Issue(
        Guid customerInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        ITaxRegistrationDirectory taxRegistrations,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        TaxInvoiceIssueRequest? body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;
        var requestFingerprint = Subledger.RequestFingerprint(new
        {
            CustomerInvoiceId = customerInvoiceId,
            TransactionCode = body?.TransactionCode,
            IssueDate = body?.IssueDate,
        });

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.TaxInvoiceIssue,
            requestFingerprint,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.TaxInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the idempotency key.");

            if (existing.CustomerInvoiceId != customerInvoiceId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key was used to issue a tax invoice for another customer invoice.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockCustomerInvoiceAsync(database, tenantId, customerInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, invoice.LegalEntityId, cancellationToken);

        var raced = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.TaxInvoiceIssue,
            requestFingerprint,
            cancellationToken);

        if (raced is not null)
        {
            var existing = await database.TaxInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == raced.DocumentId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the idempotency key.");

            if (existing.CustomerInvoiceId != customerInvoiceId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key was used to issue a tax invoice for another customer invoice.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        if (invoice.Status is not (SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid or SubledgerStatuses.Paid))
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.InvoiceInvalid,
                "A tax invoice can be issued only for a posted, partially paid, or paid customer invoice.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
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
            throw new Rejection(
                TaxInvoiceRejectionCodes.ActiveExists,
                "The customer invoice already has an active tax invoice.",
                new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
        }

        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var build = await TaxInvoiceWriter.BuildAsync(
            database,
            partners,
            customerCreditSettings,
            taxRegistrations,
            numbering,
            tenantId,
            session.UserId,
            now,
            invoice,
            entity,
            body?.TransactionCode,
            body?.IssueDate,
            null,
            null,
            cancellationToken);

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
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The tax invoice changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var replayed = await Subledger.FindIdempotencyAsync(
                database,
                tenantId,
                idempotencyKey,
                SubledgerOperations.TaxInvoiceIssue,
                requestFingerprint,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.TaxInvoices
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    if (existing.CustomerInvoiceId != customerInvoiceId)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                            "The Idempotency-Key was used to issue a tax invoice for another customer invoice.",
                            new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
                    }

                    await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);
                    httpContext.SetVersionHeader(existing.Version);
                    return Results.Ok(await ViewAsync(database, existing, cancellationToken));
                }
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
                throw new Rejection(
                    TaxInvoiceRejectionCodes.ActiveExists,
                    "The customer invoice already has an active tax invoice.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = customerInvoiceId.ToString() });
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The tax invoice was issued concurrently under another identity.");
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
                    build.Invoice.Number,
                    build.Invoice.CustomerInvoiceId,
                    build.Invoice.CustomerInvoiceNumber,
                    build.Invoice.CustomerId,
                    build.Invoice.IssueDate,
                    build.Invoice.TransactionCode,
                    build.Invoice.Currency,
                    build.Invoice.NetAmount,
                    build.Invoice.TaxAmount,
                    build.Invoice.GrossAmount,
                    build.Invoice.Status,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(build.Invoice.Version);
        return Results.Created(
            $"/api/v1/tax-invoices/{build.Invoice.Id}",
            await ViewAsync(database, build.Invoice, cancellationToken));
    }
}
