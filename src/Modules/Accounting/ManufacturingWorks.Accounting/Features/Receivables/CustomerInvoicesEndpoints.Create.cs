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

internal static partial class CustomerInvoicesEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        IPaymentTermsDirectory paymentTerms,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CustomerInvoiceCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var requestFingerprint = Subledger.RequestFingerprint(body);
        var now = DateTimeOffset.UtcNow;

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerInvoiceCreate,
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

            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);
        Format.EnsureIdentifier(body.CustomerId, "customerId");
        Format.EnsureIdentifier(body.DeliveryId, "deliveryId");
        Subledger.EnsureDate(body.InvoiceDate, "invoiceDate");

        var deliveryNumber = Subledger.RequiredText(body.DeliveryNumber, "deliveryNumber", 64);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");

        var partner = await partners.Get(tenantId, body.CustomerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner is not a customer.");
        }

        var requestedTerms = CustomerInvoicePosting.Optional(body.PaymentTerms, "paymentTerms", 32);
        var creditSettings = await customerCreditSettings.Get(tenantId, body.CustomerId, body.LegalEntityId, cancellationToken);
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

        var dueDate = paymentTerm is null ? body.InvoiceDate : paymentTerm.DueDate(body.InvoiceDate);

        var inputs = new List<CustomerInvoiceLineInput>();

        var lineRequests = body.Lines ?? [];

        for (var index = 0; index < lineRequests.Count; index++)
        {
            var line = lineRequests[index] ?? throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A customer invoice line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            Subledger.EnsureAmountCurrency(line.UnitPrice, currency, $"lines[{index}].unitPrice");

            inputs.Add(new CustomerInvoiceLineInput(
                line.ItemId,
                line.Quantity ?? 0m,
                line.Uom ?? "",
                AccountingFormat.ParseAmount(line.UnitPrice, $"lines[{index}].unitPrice"),
                line.TaxCode ?? "",
                line.Description));
        }

        var prepared = await CustomerInvoicePosting.PrepareAsync(
            database,
            tenantId,
            body.LegalEntityId,
            inputs,
            cancellationToken);

        var duplicate = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DeliveryId == body.DeliveryId,
                cancellationToken);

        if (duplicate is not null)
        {
            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, duplicate.LegalEntityId, cancellationToken);

            if (duplicate.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_DUPLICATE_INVOICE,
                    "A draft customer invoice already exists for the delivery.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = duplicate.Id.ToString() });
            }

            return Results.Ok(await ViewAsync(database, duplicate, cancellationToken));
        }

        var invoiceId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(
            database,
            numbering,
            SubledgerDocuments.CustomerInvoice,
            body.LegalEntityId,
            cancellationToken);

        var invoice = new CustomerInvoice
        {
            Id = invoiceId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            CustomerId = body.CustomerId,
            Number = number,
            DeliveryId = body.DeliveryId,
            DeliveryNumber = deliveryNumber,
            InvoiceDate = body.InvoiceDate,
            DueDate = dueDate,
            PaymentTermsCode = paymentTerm?.Code ?? termsCode,
            TaxRegistration = CustomerInvoicePosting.Optional(body.TaxRegistration, "taxRegistration", 64),
            Currency = currency,
            Status = SubledgerStatuses.Draft,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            OpenAmount = 0m,
            CorrectsInvoiceId = body.CorrectsInvoiceId,
            CreatedByUserId = session.UserId,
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
            SubledgerOperations.CustomerInvoiceCreate,
            requestFingerprint,
            invoiceId,
            now);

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
                SubledgerOperations.CustomerInvoiceCreate,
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
                    await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

                    return Results.Ok(await ViewAsync(database, existing, cancellationToken));
                }
            }

            var identity = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.DeliveryId == body.DeliveryId,
                    cancellationToken);

            if (identity is not null)
            {
                await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, identity.LegalEntityId, cancellationToken);

                return Results.Ok(await ViewAsync(database, identity, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_DUPLICATE_INVOICE,
                "Another customer invoice claimed the same delivery concurrently.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.customer_invoice.create",
                "CustomerInvoice",
                invoice.Id,
                invoice.LegalEntityId,
                null,
                new
                {
                    invoice.Number,
                    invoice.CustomerId,
                    invoice.DeliveryId,
                    invoice.DeliveryNumber,
                    invoice.Currency,
                    invoice.NetAmount,
                    invoice.TaxAmount,
                    invoice.GrossAmount,
                    invoice.Status,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(invoice.Version);
        return Results.Created(
            $"/api/v1/customer-invoices/{invoice.Id}",
            await ViewAsync(database, invoice, cancellationToken));
    }
}
