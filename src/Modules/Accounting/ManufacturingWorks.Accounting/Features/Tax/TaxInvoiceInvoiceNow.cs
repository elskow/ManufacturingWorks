using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Xml.Linq;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record InvoiceNowPartyView(
    string Name,
    string? RegistrationNumber,
    string? RegistrationType,
    string? Address,
    bool VatRegistered);

internal sealed record InvoiceNowLineView(
    int LineNo,
    string? ItemCode,
    Guid ItemId,
    string Description,
    decimal Quantity,
    string Uom,
    decimal UnitPrice,
    string TaxCode,
    decimal TaxRate,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record InvoiceNowExportView(
    string Schema,
    string Boundary,
    string Status,
    string DocumentNumber,
    string CustomerInvoiceNumber,
    DateOnly IssueDate,
    string Currency,
    InvoiceNowPartyView Seller,
    InvoiceNowPartyView Buyer,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount,
    IReadOnlyList<InvoiceNowLineView> Lines);

internal static partial class TaxInvoiceRejectionCodes
{
    internal const string InvoiceNowSellerNotSingapore = "ACCOUNTING_INVOICENOW_SELLER_NOT_SINGAPORE";
    internal const string InvoiceNowSellerNotGstRegistered = "ACCOUNTING_INVOICENOW_SELLER_NOT_GST_REGISTERED";
}

internal static partial class TaxInvoicesEndpoints
{
    internal const string InvoiceNowSchema = "manufacturingworks.invoicenow.v1";
    internal const string InvoiceNowBoundary = "export-only; deliver through your InvoiceNow access point; no automatic submission";

    internal static async Task<IResult> InvoiceNow(
        Guid taxInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IItemCatalog itemCatalog,
        ClaimsPrincipal principal,
        string? format,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var normalizedFormat = string.IsNullOrWhiteSpace(format) ? "json" : format.Trim().ToLowerInvariant();

        if (normalizedFormat is not ("json" or "xml"))
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.ExportFormatInvalid,
                "format must be json or xml.",
                new Dictionary<string, string> { ["format"] = "json or xml." });
        }

        var invoice = await database.TaxInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == taxInvoiceId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tax invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, invoice.LegalEntityId, cancellationToken);

        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);

        if (!string.Equals(entity.CountryCode, "SG", StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.InvoiceNowSellerNotSingapore,
                "InvoiceNow export is available only for Singapore legal entities.",
                new Dictionary<string, string> { ["legalEntityId"] = invoice.LegalEntityId.ToString() });
        }

        if (!invoice.SellerIsVatRegistered)
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.InvoiceNowSellerNotGstRegistered,
                "The seller is not GST registered and cannot export an InvoiceNow GST invoice.",
                new Dictionary<string, string> { ["legalEntityId"] = invoice.LegalEntityId.ToString() });
        }

        if (invoice.Status != TaxInvoiceStatuses.Issued)
        {
            throw new Rejection(
                TaxInvoiceRejectionCodes.StatusInvalid,
                "Only an issued tax invoice can be prepared for InvoiceNow export.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        var lines = await database.TaxInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.TaxInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);
        var itemIds = lines.Select(x => x.ItemId).Distinct().ToList();
        var items = itemIds.Count == 0
            ? []
            : await itemCatalog.GetMany(tenantId, itemIds, cancellationToken);
        var itemCodes = items.ToDictionary(x => x.ItemId, x => x.Code);
        var view = BuildInvoiceNow(invoice, lines, itemCodes);

        return normalizedFormat == "xml"
            ? Results.Text(BuildInvoiceNowXml(view), "application/xml; charset=utf-8")
            : Results.Ok(view);
    }

    private static InvoiceNowExportView BuildInvoiceNow(
        TaxInvoice invoice,
        IReadOnlyList<TaxInvoiceLine> lines,
        IReadOnlyDictionary<Guid, string> itemCodes)
    {
        return new InvoiceNowExportView(
            InvoiceNowSchema,
            InvoiceNowBoundary,
            invoice.Status,
            invoice.Number,
            invoice.CustomerInvoiceNumber,
            invoice.IssueDate,
            invoice.Currency,
            new InvoiceNowPartyView(
                invoice.SellerLegalEntityName,
                invoice.SellerTaxRegistrationNumber,
                invoice.SellerTaxRegistrationType,
                invoice.SellerRegisteredAddress,
                invoice.SellerIsVatRegistered),
            new InvoiceNowPartyView(
                invoice.BuyerName ?? "",
                invoice.BuyerTaxRegistrationNumber,
                invoice.BuyerTaxRegistrationType,
                null,
                !string.IsNullOrWhiteSpace(invoice.BuyerTaxRegistrationNumber)),
            invoice.NetAmount,
            invoice.TaxAmount,
            invoice.GrossAmount,
            lines.Select(line => new InvoiceNowLineView(
                line.LineNo,
                itemCodes.GetValueOrDefault(line.ItemId),
                line.ItemId,
                line.Description ?? itemCodes.GetValueOrDefault(line.ItemId) ?? line.ItemId.ToString(),
                line.Quantity,
                line.Uom,
                line.UnitPrice,
                line.TaxCode,
                line.TaxRate,
                line.NetAmount,
                line.TaxAmount,
                line.GrossAmount)).ToList());
    }

    private static string BuildInvoiceNowXml(InvoiceNowExportView invoice)
    {
        XNamespace invoiceNs = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
        XNamespace cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
        XNamespace cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

        var document = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(invoiceNs + "Invoice",
                new XAttribute("xmlns:cac", cac),
                new XAttribute("xmlns:cbc", cbc),
                new XElement(cbc + "CustomizationID", "urn:peppol:pint:billing-1@sg-1"),
                new XElement(cbc + "ProfileID", "urn:peppol:bis:billing"),
                new XElement(cbc + "ID", invoice.DocumentNumber),
                new XElement(cbc + "IssueDate", invoice.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XElement(cbc + "InvoiceTypeCode", "380"),
                new XElement(cbc + "DocumentCurrencyCode", invoice.Currency),
                new XElement(cbc + "BuyerReference", invoice.CustomerInvoiceNumber),
                PartyElement(cac, cbc, "AccountingSupplierParty", invoice.Seller, "GST"),
                PartyElement(cac, cbc, "AccountingCustomerParty", invoice.Buyer, "GST"),
                new XElement(cac + "TaxTotal",
                    new XElement(cbc + "TaxAmount", new XAttribute("currencyID", invoice.Currency), invoice.TaxAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                    new XElement(cac + "TaxSubtotal",
                        new XElement(cbc + "TaxableAmount", new XAttribute("currencyID", invoice.Currency), invoice.NetAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                        new XElement(cbc + "TaxAmount", new XAttribute("currencyID", invoice.Currency), invoice.TaxAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                        new XElement(cac + "TaxCategory",
                            new XElement(cbc + "ID", "SR"),
                            new XElement(cbc + "Percent", "9"),
                            new XElement(cac + "TaxScheme",
                                new XElement(cbc + "ID", "GST"))))),
                new XElement(cac + "LegalMonetaryTotal",
                    new XElement(cbc + "LineExtensionAmount", new XAttribute("currencyID", invoice.Currency), invoice.NetAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                    new XElement(cbc + "TaxExclusiveAmount", new XAttribute("currencyID", invoice.Currency), invoice.NetAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                    new XElement(cbc + "TaxInclusiveAmount", new XAttribute("currencyID", invoice.Currency), invoice.GrossAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                    new XElement(cbc + "PayableAmount", new XAttribute("currencyID", invoice.Currency), invoice.GrossAmount.ToString("0.####", CultureInfo.InvariantCulture))),
                invoice.Lines.Select(line =>
                    new XElement(cac + "InvoiceLine",
                        new XElement(cbc + "ID", line.LineNo.ToString(CultureInfo.InvariantCulture)),
                        new XElement(cbc + "InvoicedQuantity", new XAttribute("unitCode", line.Uom), line.Quantity.ToString("0.######", CultureInfo.InvariantCulture)),
                        new XElement(cbc + "LineExtensionAmount", new XAttribute("currencyID", invoice.Currency), line.NetAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                        new XElement(cac + "TaxTotal",
                            new XElement(cbc + "TaxAmount", new XAttribute("currencyID", invoice.Currency), line.TaxAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                            new XElement(cac + "TaxSubtotal",
                                new XElement(cbc + "TaxableAmount", new XAttribute("currencyID", invoice.Currency), line.NetAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                                new XElement(cbc + "TaxAmount", new XAttribute("currencyID", invoice.Currency), line.TaxAmount.ToString("0.####", CultureInfo.InvariantCulture)),
                                new XElement(cac + "TaxCategory",
                                    new XElement(cbc + "ID", line.TaxRate == 0m ? "Z" : "SR"),
                                    new XElement(cbc + "Percent", line.TaxRate.ToString("0.####", CultureInfo.InvariantCulture)),
                                    new XElement(cac + "TaxScheme",
                                        new XElement(cbc + "ID", "GST"))))),
                        new XElement(cac + "Item",
                            new XElement(cbc + "Name", line.Description),
                            new XElement(cbc + "Description", line.ItemCode ?? line.Description),
                            new XElement(cac + "SellersItemIdentification",
                                new XElement(cbc + "ID", line.ItemCode ?? line.ItemId.ToString()))),
                        new XElement(cac + "Price",
                            new XElement(cbc + "PriceAmount", new XAttribute("currencyID", invoice.Currency), line.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture)))))));

        var builder = new StringBuilder();
        using (var writer = System.Xml.XmlWriter.Create(builder, new System.Xml.XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            document.Save(writer);
        }

        return builder.ToString();
    }

    private static XElement PartyElement(
        XNamespace cac,
        XNamespace cbc,
        string elementName,
        InvoiceNowPartyView party,
        string taxScheme)
    {
        var partyElement = new XElement(cac + "Party",
            new XElement(cac + "PartyName",
                new XElement(cbc + "Name", party.Name)));

        if (!string.IsNullOrWhiteSpace(party.Address))
        {
            partyElement.Add(new XElement(cac + "PostalAddress",
                new XElement(cbc + "StreetName", party.Address)));
        }

        if (!string.IsNullOrWhiteSpace(party.RegistrationNumber))
        {
            partyElement.Add(new XElement(cac + "PartyTaxScheme",
                new XElement(cbc + "CompanyID", party.RegistrationNumber),
                new XElement(cac + "TaxScheme",
                    new XElement(cbc + "ID", taxScheme))));
        }

        return new XElement(cac + elementName, partyElement);
    }
}
