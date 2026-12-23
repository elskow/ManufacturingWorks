using ManufacturingWorks.Contracts;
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

public sealed class CustomerInvoicing(
    AccountingDbContext database,
    ILegalEntityDirectory legalEntities,
    IExchangeRateReader fxRates,
    IBusinessPartnerDirectory partners,
    IPaymentTermsDirectory paymentTerms,
    ICustomerCreditSettings customerCreditSettings,
    IDocumentNumbering numbering,
    IHttpContextAccessor httpContextAccessor,
    IAuditTrail auditTrail) : ContractICustomerInvoicing
{
    public async Task<ContractCustomerInvoiceResult> RequestInvoice(
        ContractCustomerInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty)
        {
            throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "Customer invoicing requires a tenant identifier.");
        }

        var tenantId = request.TenantId;
        var actorUserId = request.ActorUserId;
        var idempotencyKey = (request.IdempotencyKey ?? "").Trim();

        if (idempotencyKey.Length is 0 or > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "IdempotencyKey is required and may not exceed 200 characters.");
        }

        var requestFingerprint = Subledger.RequestFingerprint(new
        {
            request.TenantId,
            request.ActorUserId,
            request.LegalEntityId,
            request.CustomerId,
            request.DeliveryId,
            request.DeliveryNumber,
            request.InvoiceDate,
            request.Currency,
            request.PaymentTermsCode,
            request.TaxRegistration,
            request.Lines,
        });

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerInvoiceRequest,
            requestFingerprint,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches the idempotency key.");

            return Result(existing);
        }

        Format.EnsureIdentifier(request.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(request.CustomerId, "customerId");
        Format.EnsureIdentifier(request.DeliveryId, "deliveryId");
        Subledger.EnsureDate(request.InvoiceDate, "invoiceDate");

        var deliveryNumber = Subledger.RequiredText(request.DeliveryNumber, "deliveryNumber", 64);

        var entity = await legalEntities.Get(request.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(request.Currency, "currency");
        var fx = await Subledger.ResolveFxAsync(fxRates, tenantId, currency, entity.BaseCurrency, request.InvoiceDate, cancellationToken);

        var partner = await partners.Get(tenantId, request.CustomerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner is not a customer.");
        }

        var requestedTerms = CustomerInvoicePosting.Optional(request.PaymentTermsCode, "paymentTermsCode", 32);
        var creditSettings = await customerCreditSettings.Get(tenantId, request.CustomerId, request.LegalEntityId, cancellationToken);
        var profileTerms = string.IsNullOrWhiteSpace(creditSettings?.PaymentTermCode)
            ? null
            : creditSettings!.PaymentTermCode!.Trim().ToUpperInvariant();
        var termsCode = requestedTerms ?? profileTerms;
        PaymentTermSnapshot? paymentTerm = null;

        if (!string.IsNullOrWhiteSpace(termsCode))
        {
            paymentTerm = await paymentTerms.Find(tenantId, termsCode, cancellationToken);

            if (paymentTerm is null || !paymentTerm.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PAYMENT_TERM_UNKNOWN,
                    $"No active payment term {termsCode} is configured for the tenant.",
                    new Dictionary<string, string> { ["paymentTermsCode"] = termsCode });
            }
        }

        var dueDate = paymentTerm is null ? request.InvoiceDate : paymentTerm.DueDate(request.InvoiceDate);
        var taxRegistration = CustomerInvoicePosting.Optional(request.TaxRegistration, "taxRegistration", 64);

        if (request.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A customer invoice requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var inputs = new List<CustomerInvoiceLineInput>(request.Lines.Count);

        foreach (var line in request.Lines)
        {
            if (line is null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A customer invoice line may not be null.",
                    new Dictionary<string, string> { ["lines"] = "No null line." });
            }

            inputs.Add(new CustomerInvoiceLineInput(
                line.ItemId,
                line.Quantity,
                line.Uom,
                line.UnitPrice,
                line.TaxCode ?? "",
                line.Description));
        }

        var prepared = await CustomerInvoicePosting.PrepareAsync(
            database,
            tenantId,
            request.LegalEntityId,
            inputs,
            cancellationToken);

        var duplicate = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DeliveryId == request.DeliveryId,
                cancellationToken);

        if (duplicate is not null)
        {
            if (duplicate.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_DUPLICATE_INVOICE,
                    "A draft customer invoice already exists for the delivery.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = duplicate.Id.ToString() });
            }

            return Result(duplicate);
        }

        var invoiceId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(
            database,
            numbering,
            SubledgerDocuments.CustomerInvoice,
            request.LegalEntityId,
            cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var invoice = new CustomerInvoice
        {
            Id = invoiceId,
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            CustomerId = request.CustomerId,
            Number = number,
            DeliveryId = request.DeliveryId,
            DeliveryNumber = deliveryNumber,
            InvoiceDate = request.InvoiceDate,
            DueDate = dueDate,
            PaymentTermsCode = paymentTerm?.Code ?? termsCode,
            TaxRegistration = taxRegistration,
            Currency = currency,
            Status = SubledgerStatuses.Draft,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            OpenAmount = 0m,
            CreatedByUserId = actorUserId,
            CreatedAt = now,
            Version = 1,
        };

        var lines = CustomerInvoicePosting.Lines(invoiceId, tenantId, prepared);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.CustomerInvoices.Add(invoice);
        database.CustomerInvoiceLines.AddRange(lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerInvoiceRequest,
            requestFingerprint,
            invoiceId,
            invoice.CreatedAt);

        var result = await CustomerInvoicePosting.PostLockedAsync(
            database,
            numbering,
            invoice,
            lines,
            tenantId,
            actorUserId,
            httpContextAccessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N"),
            idempotencyKey,
            now,
            cancellationToken,
            fx: fx);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var replayed = await Subledger.FindIdempotencyAsync(
                database,
                tenantId,
                idempotencyKey,
                SubledgerOperations.CustomerInvoiceRequest,
                requestFingerprint,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.CustomerInvoices
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    return Result(existing);
                }
            }

            var identity = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.DeliveryId == request.DeliveryId,
                    cancellationToken);

            if (identity is not null && identity.Status != SubledgerStatuses.Draft)
            {
                return Result(identity);
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_DUPLICATE_INVOICE,
                "Another customer invoice claimed the same delivery concurrently.");
        }

        await Subledger.AuditJournalAsync(auditTrail, result.Journal.Entry, cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.customer_invoice.post",
                "CustomerInvoice",
                result.Invoice.Id,
                result.Invoice.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    result.Invoice.Number,
                    result.Invoice.CustomerId,
                    result.Invoice.DeliveryId,
                    status = result.Invoice.Status,
                    result.Invoice.OpenAmount,
                    journalEntryId = result.Journal.Entry.Id,
                }),
            cancellationToken);

        return Result(result.Invoice);
    }

    private static ContractCustomerInvoiceResult Result(CustomerInvoice invoice) => new(
        invoice.Id,
        invoice.Number,
        invoice.NetAmount,
        invoice.TaxAmount,
        invoice.GrossAmount,
        invoice.Currency);
}
