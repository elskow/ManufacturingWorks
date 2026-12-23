using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record TaxInvoiceBuild(
    TaxInvoice Invoice,
    IReadOnlyList<TaxInvoiceLine> Lines);

internal static class TaxInvoiceWriter
{
    internal static async Task<TaxInvoiceBuild> BuildAsync(
        AccountingDbContext database,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        ITaxRegistrationDirectory taxRegistrations,
        IDocumentNumbering numbering,
        Guid tenantId,
        Guid actorUserId,
        DateTimeOffset now,
        CustomerInvoice invoice,
        LegalEntitySnapshot entity,
        string? transactionCode,
        DateOnly? issueDate,
        Guid? replacesTaxInvoiceId,
        string? replacementReason,
        CancellationToken cancellationToken)
    {
        if (entity.IsVatRegistered is not true)
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.SellerNotVatRegistered,
                "The legal entity is not registered for VAT and cannot issue a tax invoice.",
                new Dictionary<string, string> { ["legalEntityId"] = invoice.LegalEntityId.ToString() });
        }

        var partner = await partners.Get(tenantId, invoice.CustomerId, cancellationToken);
        var creditSettings = await customerCreditSettings.Get(tenantId, invoice.CustomerId, invoice.LegalEntityId, cancellationToken);
        var invoiceTaxRegistration = NormalizeText(invoice.TaxRegistration);
        var creditTaxRegistration = NormalizeText(creditSettings?.TaxRegistration);
        var buyerTaxRegistration = invoiceTaxRegistration ?? creditTaxRegistration;
        var buyerRegistrationType = invoiceTaxRegistration is not null && invoiceTaxRegistration != creditTaxRegistration
            ? await taxRegistrations.FindType(tenantId, invoice.CustomerId, invoiceTaxRegistration, cancellationToken)
            : creditSettings?.TaxRegistrationType;
        var sellerTaxRegistrationNumber = TrimOrNull(entity.TaxRegistrationNumber, 64);
        var buyerTaxRegistrationNumber = TrimOrNull(buyerTaxRegistration, 64);
        var sourceLines = await database.CustomerInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CustomerInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (sourceLines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_UNBALANCED,
                "The customer invoice carries no lines to invoice for tax.");
        }

        var code = NormalizeTransactionCode(transactionCode);
        var resolvedIssueDate = issueDate ?? invoice.InvoiceDate;

        if (resolvedIssueDate == default)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "issueDate is required.",
                new Dictionary<string, string> { ["issueDate"] = "Required." });
        }

        var number = await Subledger.NumberAsync(
            database,
            numbering,
            SubledgerDocuments.TaxInvoice,
            invoice.LegalEntityId,
            cancellationToken);
        var taxInvoiceId = Guid.NewGuid();
        var sellerName = NormalizeText(entity.LegalEntityName) ?? "";
        var taxInvoice = new TaxInvoice
        {
            Id = taxInvoiceId,
            TenantId = tenantId,
            LegalEntityId = invoice.LegalEntityId,
            CustomerInvoiceId = invoice.Id,
            CustomerInvoiceNumber = invoice.Number,
            CustomerId = invoice.CustomerId,
            Number = number,
            IssueDate = resolvedIssueDate,
            TransactionCode = code,
            Status = TaxInvoiceStatuses.Issued,
            Currency = invoice.Currency,
            SellerLegalEntityName = Format.TrimTo(sellerName, 128),
            SellerTaxRegistrationNumber = sellerTaxRegistrationNumber,
            SellerTaxRegistrationType = IdentityType("NPWP", sellerTaxRegistrationNumber, entity.CountryCode),
            SellerIsVatRegistered = true,
            SellerTaxOfficeCode = TrimOrNull(entity.TaxOfficeCode, 64),
            SellerRegisteredAddress = TrimOrNull(entity.RegisteredAddress, 512),
            BuyerName = TrimOrNull(partner.Name, 128),
            BuyerTaxRegistrationNumber = buyerTaxRegistrationNumber,
            BuyerTaxRegistrationType = IdentityType(buyerRegistrationType, buyerTaxRegistrationNumber, partner.CountryCode),
            NetAmount = invoice.NetAmount,
            TaxAmount = invoice.TaxAmount,
            GrossAmount = invoice.GrossAmount,
            ReplacesTaxInvoiceId = replacesTaxInvoiceId,
            ReplacementReason = replacementReason,
            IssuedByUserId = actorUserId,
            IssuedAt = now,
            Version = 1,
        };

        var lines = sourceLines
            .Select((line, index) => new TaxInvoiceLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                TaxInvoiceId = taxInvoiceId,
                LineNo = index + 1,
                CustomerInvoiceLineId = line.Id,
                ItemId = line.ItemId,
                Description = line.Description,
                Quantity = line.Quantity,
                Uom = line.Uom,
                UnitPrice = line.UnitPrice,
                NetAmount = line.NetAmount,
                TaxCode = line.TaxCode,
                TaxRate = line.TaxRate,
                TaxAmount = line.TaxAmount,
                GrossAmount = line.GrossAmount,
            })
            .ToList();

        return new TaxInvoiceBuild(taxInvoice, lines);
    }

    private static string NormalizeTransactionCode(string? value)
    {
        var code = string.IsNullOrWhiteSpace(value) ? "01" : value.Trim();

        if (code.Length > 16)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "transactionCode may not exceed 16 characters.",
                new Dictionary<string, string> { ["transactionCode"] = "At most 16 characters." });
        }

        return code;
    }

    private static string? IdentityType(string? rawType, string? registrationNumber, string? countryCode)
    {
        if (string.IsNullOrWhiteSpace(registrationNumber))
        {
            return null;
        }

        var type = rawType?.Trim().ToUpperInvariant();

        if (string.Equals(countryCode, "SG", StringComparison.OrdinalIgnoreCase))
        {
            return "UEN";
        }

        if (type is "NPWP" or "NIK")
        {
            return type;
        }

        if (string.Equals(countryCode, "ID", StringComparison.OrdinalIgnoreCase))
        {
            return "NPWP";
        }

        return type is null or "VAT" or "EXCISE" or "OTHER" ? null : type;
    }

    private static string? NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? TrimOrNull(string? value, int maxLength)
    {
        var text = NormalizeText(value);
        return text is null ? null : Format.TrimTo(text, maxLength);
    }
}
