using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class TaxInvoicesEndpoints
{
    internal static async Task<IResult> Replace(
        Guid taxInvoiceId,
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
        TaxInvoiceReplaceRequest? body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;
        var requestFingerprint = Subledger.RequestFingerprint(new
        {
            TaxInvoiceId = taxInvoiceId,
            Reason = body?.Reason,
            TransactionCode = body?.TransactionCode,
            IssueDate = body?.IssueDate,
        });

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.TaxInvoiceReplace,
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

            if (existing.ReplacesTaxInvoiceId != taxInvoiceId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key was used to replace another tax invoice.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var original = await Subledger.LockTaxInvoiceAsync(database, tenantId, taxInvoiceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, original.LegalEntityId, cancellationToken);

        var raced = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.TaxInvoiceReplace,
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

            if (existing.ReplacesTaxInvoiceId != taxInvoiceId)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                    "The Idempotency-Key was used to replace another tax invoice.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
            }

            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        request.RequireVersion(original.Version);

        if (original.Status != TaxInvoiceStatuses.Issued)
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.StatusInvalid,
                "Only an issued tax invoice can be replaced.",
                new Dictionary<string, string> { ["status"] = original.Status });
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
            throw new Rejection(
                TaxInvoiceRejectionCodes.InvoiceInvalid,
                "A tax invoice can be replaced only for a posted, partially paid, or paid customer invoice.",
                new Dictionary<string, string> { ["status"] = sourceInvoice.Status });
        }

        var entity = await legalEntities.GetForTenant(tenantId, original.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var transactionCode = body?.TransactionCode is { } suppliedCode && !string.IsNullOrWhiteSpace(suppliedCode)
            ? suppliedCode.Trim()
            : original.TransactionCode;
        var build = await TaxInvoiceWriter.BuildAsync(
            database,
            partners,
            customerCreditSettings,
            taxRegistrations,
            numbering,
            tenantId,
            session.UserId,
            now,
            sourceInvoice,
            entity,
            transactionCode,
            body?.IssueDate ?? original.IssueDate,
            original.Id,
            reason,
            cancellationToken);

        var replacement = build.Invoice;
        var updatedOriginal = original with
        {
            Status = TaxInvoiceStatuses.Replaced,
            ReplacedByTaxInvoiceId = replacement.Id,
            ReplacementReason = reason,
            ReplacedAt = now,
            ReplacedByUserId = session.UserId,
            Version = original.Version + 1,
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
                SubledgerOperations.TaxInvoiceReplace,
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
                    if (existing.ReplacesTaxInvoiceId != taxInvoiceId)
                    {
                        throw new Rejection(
                            RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                            "The Idempotency-Key was used to replace another tax invoice.",
                            new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
                    }

                    await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);
                    httpContext.SetVersionHeader(existing.Version);
                    return Results.Ok(await ViewAsync(database, existing, cancellationToken));
                }
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The tax invoice replacement was processed concurrently under another identity.");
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
                    replacement.Number,
                    replacement.CustomerInvoiceId,
                    replacement.IssueDate,
                    replacement.TransactionCode,
                    replacement.Status,
                    replacement.ReplacesTaxInvoiceId,
                    replacement.ReplacementReason,
                    originalNumber = updatedOriginal.Number,
                    originalStatus = updatedOriginal.Status,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(replacement.Version);
        return Results.Created(
            $"/api/v1/tax-invoices/{replacement.Id}",
            await ViewAsync(database, replacement, cancellationToken));
    }
}
