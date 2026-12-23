using System.Globalization;
using System.Net;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Accounting;

internal static class AccountingDocuments
{
    internal static string CustomerInvoice(
        CustomerInvoice invoice,
        IReadOnlyList<CustomerInvoiceLine> lines,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? customer,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var builder = new StringBuilder();
        Begin(builder, $"Tax invoice {invoice.Number}");
        AppendHeader(
            builder,
            "Tax invoice",
            invoice.Number,
            invoice.Status,
            invoice.Version,
            "Posted customer invoice.");
        AppendParties(builder, legalEntity, "Customer / buyer", invoice.CustomerId, customer, invoice.TaxRegistration);
        AppendFacts(
            builder,
            ("Invoice date", Date(invoice.InvoiceDate)),
            ("Due date", Date(invoice.DueDate)),
            ("Payment terms", invoice.PaymentTermsCode),
            ("Delivery", invoice.DeliveryNumber),
            ("Posted at", Timestamp(invoice.PostedAt)),
            ("Currency", invoice.Currency));
        builder.AppendLine("<h2>Invoice lines</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine("<thead><tr><th>#</th><th>Item code</th><th>Item name</th><th>Description</th><th class=\"num\">Quantity</th><th>UOM</th><th class=\"num\">Unit price</th><th>Tax code</th><th class=\"num\">Tax rate</th><th class=\"num\">Net</th><th class=\"num\">Tax</th><th class=\"num\">Gross</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var line in lines.OrderBy(x => x.LineNo))
        {
            builder.AppendLine("<tr>");
            builder.Append("<td class=\"num\">").Append(line.LineNo.ToString(CultureInfo.InvariantCulture)).AppendLine("</td>");
            AppendItemCells(builder, line.ItemId, items);
            builder.Append("<td>").Append(Encode(OrDash(line.Description))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Format.QuantityValue(line.Quantity))).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(line.Uom)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.UnitPrice, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(line.TaxCode)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(TaxRate(line.TaxRate))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.NetAmount, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.TaxAmount, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.GrossAmount, invoice.Currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
        AppendTaxBreakdown(
            builder,
            lines.Select(line => (line.TaxCode, (decimal?)line.TaxRate, line.NetAmount, line.TaxAmount)),
            invoice.Currency);
        AppendTotals(
            builder,
            ("Net", Money(invoice.NetAmount, invoice.Currency)),
            ("Tax", Money(invoice.TaxAmount, invoice.Currency)),
            ("Gross", Money(invoice.GrossAmount, invoice.Currency)),
            ("Outstanding", Money(invoice.OpenAmount, invoice.Currency)));
        AppendSignatures(builder, "Issued by", "Customer acknowledgement");
        End(builder);
        return builder.ToString();
    }

    internal static string CustomerCreditNote(
        CustomerCreditNote note,
        IReadOnlyList<CustomerCreditNoteLine> lines,
        CustomerInvoice? originalInvoice,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? customer,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var builder = new StringBuilder();
        Begin(builder, $"Credit note {note.Number}");
        AppendHeader(
            builder,
            "Credit note",
            note.Number,
            note.Status,
            note.Version,
            "Posted customer credit note.");
        AppendParties(
            builder,
            legalEntity,
            "Customer / buyer",
            note.CustomerId,
            customer,
            originalInvoice?.TaxRegistration);
        AppendFacts(
            builder,
            ("Credit date", Date(note.CreditDate)),
            ("Corrects invoice", originalInvoice?.Number ?? note.CorrectsInvoiceId.ToString()),
            ("Original invoice date", Date(originalInvoice?.InvoiceDate)),
            ("Reason", note.Reason),
            ("Posted at", Timestamp(note.PostedAt)),
            ("Currency", note.Currency));
        builder.AppendLine("<h2>Credit note lines</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine("<thead><tr><th>#</th><th>Item code</th><th>Item name</th><th>Description</th><th class=\"num\">Quantity</th><th>UOM</th><th class=\"num\">Unit price</th><th>Tax code</th><th class=\"num\">Net</th><th class=\"num\">Tax</th><th class=\"num\">Gross</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var line in lines.OrderBy(x => x.LineNo))
        {
            builder.AppendLine("<tr>");
            builder.Append("<td class=\"num\">").Append(line.LineNo.ToString(CultureInfo.InvariantCulture)).AppendLine("</td>");
            AppendItemCells(builder, line.ItemId, items);
            builder.Append("<td>").Append(Encode(line.Description)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(line.Quantity is { } quantity ? Format.QuantityValue(quantity) : "—")).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(OrDash(line.Uom))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(line.UnitPrice is { } price ? Money(price, note.Currency) : "—")).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(OrDash(line.TaxCode))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.NetAmount, note.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.TaxAmount, note.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.GrossAmount, note.Currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
        AppendTaxBreakdown(
            builder,
            lines.Select(line => (line.TaxCode ?? "—", (decimal?)null, line.NetAmount, line.TaxAmount)),
            note.Currency);
        AppendTotals(
            builder,
            ("Net", Money(note.NetAmount, note.Currency)),
            ("Tax", Money(note.TaxAmount, note.Currency)),
            ("Gross", Money(note.GrossAmount, note.Currency)));
        AppendSignatures(builder, "Issued by", "Customer acknowledgement");
        End(builder);
        return builder.ToString();
    }

    internal static string SupplierInvoice(
        SupplierInvoice invoice,
        IReadOnlyList<SupplierInvoiceLine> lines,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? supplier,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var builder = new StringBuilder();
        Begin(builder, $"Supplier invoice {invoice.Number}");
        AppendHeader(
            builder,
            "Supplier invoice",
            invoice.Number,
            invoice.Status,
            invoice.Version,
            "Posted supplier invoice record.");
        AppendParties(builder, legalEntity, "Supplier", invoice.SupplierId, supplier, null);
        AppendFacts(
            builder,
            ("Supplier invoice number", invoice.SupplierInvoiceNumber),
            ("Invoice date", Date(invoice.InvoiceDate)),
            ("Due date", Date(invoice.DueDate)),
            ("Payment terms", invoice.PaymentTermsCode),
            ("Posted at", Timestamp(invoice.PostedAt)),
            ("Currency", invoice.Currency));
        builder.AppendLine("<h2>Invoice lines</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine("<thead><tr><th>#</th><th>Item code</th><th>Item name</th><th>Description</th><th class=\"num\">Quantity</th><th>UOM</th><th class=\"num\">Unit price</th><th>Tax code</th><th class=\"num\">Tax rate</th><th class=\"num\">Net</th><th class=\"num\">Tax</th><th class=\"num\">Gross</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var line in lines.OrderBy(x => x.LineNo))
        {
            builder.AppendLine("<tr>");
            builder.Append("<td class=\"num\">").Append(line.LineNo.ToString(CultureInfo.InvariantCulture)).AppendLine("</td>");
            AppendItemCells(builder, line.ItemId, items);
            builder.Append("<td>").Append(Encode(OrDash(line.Description))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Format.QuantityValue(line.Quantity))).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(line.Uom)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.UnitPrice, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(line.TaxCode)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(TaxRate(line.TaxRate))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.NetAmount, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.TaxAmount, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.GrossAmount, invoice.Currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
        AppendTaxBreakdown(
            builder,
            lines.Select(line => (line.TaxCode, (decimal?)line.TaxRate, line.NetAmount, line.TaxAmount)),
            invoice.Currency);
        AppendTotals(
            builder,
            ("Net", Money(invoice.NetAmount, invoice.Currency)),
            ("Tax", Money(invoice.TaxAmount, invoice.Currency)),
            ("Gross", Money(invoice.GrossAmount, invoice.Currency)),
            ("Outstanding", Money(invoice.OpenAmount, invoice.Currency)));
        AppendSignatures(builder, "Recorded by", "Approved by");
        End(builder);
        return builder.ToString();
    }

    internal static string TaxInvoice(
        TaxInvoice invoice,
        IReadOnlyList<TaxInvoiceLine> lines,
        LegalEntitySnapshot legalEntity,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var indonesian = string.Equals(legalEntity.CountryCode, "ID", StringComparison.OrdinalIgnoreCase);
        var builder = new StringBuilder();
        Begin(builder, $"{(indonesian ? "Faktur Pajak" : "Tax invoice")} {invoice.Number}", indonesian ? "id-ID" : "en");
        AppendHeader(
            builder,
            indonesian ? "Faktur Pajak" : "Tax invoice",
            invoice.Number,
            invoice.Status,
            invoice.Version,
            indonesian
                ? "Salinan cetak Faktur Pajak. Gunakan ekspor e-Faktur/Coretax untuk menyiapkan data pelaporan; dokumen ini bukan pengiriman otomatis."
                : "Printable tax invoice copy. Use the e-Faktur/Coretax export for reporting preparation; this document is not an automatic submission.");
        AppendTaxInvoiceParties(builder, legalEntity, invoice, indonesian);
        AppendFacts(
            builder,
            (indonesian ? "Tanggal Faktur" : "Issue date", Date(invoice.IssueDate)),
            (indonesian ? "Kode Transaksi" : "Transaction code", invoice.TransactionCode),
            (indonesian ? "Mata Uang" : "Currency", invoice.Currency),
            (indonesian ? "Diterbitkan pada" : "Issued at", Timestamp(invoice.IssuedAt)),
            (indonesian ? "Status" : "Status", invoice.Status));
        builder.AppendLine(indonesian ? "<h2>Baris Faktur</h2>" : "<h2>Invoice lines</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine(indonesian
            ? "<thead><tr><th>#</th><th>Kode Barang/Jasa</th><th>Nama Barang/Jasa</th><th>Deskripsi</th><th class=\"num\">Jumlah</th><th>Satuan</th><th class=\"num\">Harga Satuan</th><th>Kode Pajak</th><th class=\"num\">Tarif Pajak</th><th class=\"num\">DPP</th><th class=\"num\">PPN</th><th class=\"num\">Total</th></tr></thead>"
            : "<thead><tr><th>#</th><th>Item code</th><th>Item name</th><th>Description</th><th class=\"num\">Quantity</th><th>UOM</th><th class=\"num\">Unit price</th><th>Tax code</th><th class=\"num\">Tax rate</th><th class=\"num\">Net</th><th class=\"num\">Tax</th><th class=\"num\">Gross</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var line in lines.OrderBy(x => x.LineNo))
        {
            builder.AppendLine("<tr>");
            builder.Append("<td class=\"num\">").Append(line.LineNo.ToString(CultureInfo.InvariantCulture)).AppendLine("</td>");
            AppendItemCells(builder, line.ItemId, items);
            builder.Append("<td>").Append(Encode(OrDash(line.Description))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Format.QuantityValue(line.Quantity))).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(line.Uom)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.UnitPrice, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td>").Append(Encode(line.TaxCode)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(TaxRate(line.TaxRate))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.NetAmount, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.TaxAmount, invoice.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.GrossAmount, invoice.Currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
        AppendTaxBreakdown(
            builder,
            lines.Select(line => (line.TaxCode, (decimal?)line.TaxRate, line.NetAmount, line.TaxAmount)),
            invoice.Currency,
            indonesian ? "Rincian Pajak" : "Tax breakdown",
            indonesian ? "Kode Pajak" : "Tax code",
            indonesian ? "Tarif" : "Rate",
            indonesian ? "DPP" : "Taxable amount",
            indonesian ? "Nilai Pajak" : "Tax amount");
        AppendTotals(
            builder,
            (indonesian ? "DPP" : "Net", Money(invoice.NetAmount, invoice.Currency)),
            (indonesian ? "PPN" : "Tax", Money(invoice.TaxAmount, invoice.Currency)),
            (indonesian ? "Total" : "Gross", Money(invoice.GrossAmount, invoice.Currency)));
        AppendSignatures(
            builder,
            indonesian ? "Penerbit" : "Issued by",
            indonesian ? "Pembeli" : "Customer acknowledgement",
            indonesian ? "Nama / tanda tangan / tanggal" : "Name / signature / date");
        End(
            builder,
            indonesian
                ? "Dihasilkan dari catatan Faktur Pajak yang tersimpan. Tidak memerlukan sumber daya eksternal untuk dicetak."
                : null);
        return builder.ToString();
    }

    private static void AppendTaxInvoiceParties(
        StringBuilder builder,
        LegalEntitySnapshot entity,
        TaxInvoice invoice,
        bool indonesian)
    {
        builder.AppendLine("<section class=\"parties\">");
        builder.AppendLine("<div class=\"card\">");
        builder.Append("<h3>").Append(Encode(indonesian ? "Penjual" : "Seller")).AppendLine("</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(EntityName(entity))).AppendLine("</p>");
        if (!string.IsNullOrWhiteSpace(invoice.SellerRegisteredAddress))
        {
            builder.Append("<p class=\"instructions\">").Append(Encode(invoice.SellerRegisteredAddress)).AppendLine("</p>");
        }
        builder.Append("<p class=\"sub\">").Append(Encode(indonesian ? "NPWP/NIK: " : "Tax identity: "))
            .Append(Encode(TaxIdentity(invoice.SellerTaxRegistrationType, invoice.SellerTaxRegistrationNumber))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">").Append(Encode(indonesian ? "Kode kantor pajak: " : "Tax office code: "))
            .Append(Encode(OrDash(invoice.SellerTaxOfficeCode))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">").Append(Encode(indonesian ? "Status PKP: " : "VAT registered: "))
            .Append(invoice.SellerIsVatRegistered ? (indonesian ? "Ya" : "Yes") : (indonesian ? "Tidak" : "No")).AppendLine("</p>");
        builder.AppendLine("</div>");
        builder.AppendLine("<div class=\"card\">");
        builder.Append("<h3>").Append(Encode(indonesian ? "Pembeli" : "Buyer")).AppendLine("</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(OrDash(invoice.BuyerName))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">").Append(Encode(indonesian ? "NPWP/NIK: " : "Tax identity: "))
            .Append(Encode(TaxIdentity(invoice.BuyerTaxRegistrationType, invoice.BuyerTaxRegistrationNumber))).AppendLine("</p>");
        builder.AppendLine("</div>");
        builder.AppendLine("</section>");
    }

    private static string TaxIdentity(string? type, string? number) =>
        string.IsNullOrWhiteSpace(number)
            ? "—"
            : string.IsNullOrWhiteSpace(type) ? number : $"{type} {number}";

    private static void Begin(StringBuilder builder, string title, string language = "en")
    {
        builder.AppendLine("<!DOCTYPE html>");
        builder.Append("<html lang=\"").Append(Encode(language)).AppendLine("\">");
        builder.AppendLine("<head>");
        builder.AppendLine("<meta charset=\"utf-8\">");
        builder.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        builder.Append("<title>").Append(Encode(title)).AppendLine("</title>");
        builder.AppendLine("""
            <style>
              :root { color-scheme: light; }
              * { box-sizing: border-box; }
              body { margin: 0; color: #17212b; background: #f5f7f8; font: 13px/1.45 "Segoe UI", Arial, sans-serif; }
              main { width: min(1100px, calc(100% - 32px)); margin: 28px auto; padding: 36px; background: #fff; border: 1px solid #d7dfe5; }
              header { display: flex; justify-content: space-between; gap: 24px; border-bottom: 2px solid #17212b; padding-bottom: 16px; }
              h1 { margin: 4px 0 0; font-size: 24px; line-height: 1.2; }
              h2 { margin: 22px 0 8px; font-size: 14px; }
              p { margin: 0; }
              .eyebrow { color: #5c6b78; font-size: 11px; font-weight: 700; letter-spacing: .08em; text-transform: uppercase; }
              .status { align-self: flex-start; border: 1px solid #9aa8b4; padding: 4px 10px; border-radius: 4px; font-size: 12px; font-weight: 700; text-transform: uppercase; white-space: nowrap; }
              .parties { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 18px; margin-top: 20px; }
              .card { border: 1px solid #d7dfe5; padding: 12px 14px; }
              .card h3 { margin: 0 0 6px; color: #5c6b78; font-size: 11px; letter-spacing: .05em; text-transform: uppercase; }
              .party-name { font-weight: 700; }
              .sub { color: #5c6b78; font-size: 11px; }
              .facts { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px 20px; margin-top: 16px; }
              .fact span { display: block; color: #5c6b78; font-size: 10px; font-weight: 700; letter-spacing: .05em; text-transform: uppercase; }
              .fact strong { display: block; margin-top: 2px; font-size: 12px; overflow-wrap: anywhere; }
              .mono { font-family: "SFMono-Regular", Consolas, "Liberation Mono", monospace; }
              table { width: 100%; border-collapse: collapse; font-size: 11px; }
              th, td { border: 1px solid #d7dfe5; padding: 6px 7px; text-align: left; vertical-align: top; overflow-wrap: anywhere; }
              th { background: #f0f4f6; color: #42505c; font-size: 10px; text-transform: uppercase; letter-spacing: .04em; }
              .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
              .notice { margin-top: 14px; padding: 9px 12px; border: 1px solid #d7dfe5; background: #f7f9fa; font-size: 11px; }
              .instructions { margin-top: 8px; white-space: pre-wrap; overflow-wrap: anywhere; }
              .totals { margin-top: 14px; display: flex; justify-content: flex-end; }
              .totals dl { min-width: 280px; margin: 0; border: 1px solid #d7dfe5; }
              .totals div { display: flex; justify-content: space-between; gap: 16px; padding: 7px 10px; border-top: 1px solid #d7dfe5; }
              .totals div:first-child { border-top: 0; }
              .totals dt { color: #5c6b78; }
              .totals dd { margin: 0; font-weight: 700; font-variant-numeric: tabular-nums; }
              .signatures { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 28px; margin-top: 34px; }
              .signature { border-top: 1px solid #17212b; padding-top: 6px; color: #5c6b78; font-size: 11px; }
              .signature strong { display: block; margin-bottom: 22px; color: #17212b; }
              footer { margin-top: 24px; color: #5c6b78; font-size: 10px; }
              @media (max-width: 720px) { main { padding: 20px; margin: 16px auto; } .parties, .facts, .signatures { grid-template-columns: 1fr; } header { display: block; } .status { display: inline-block; margin-top: 10px; } }
              @media print { body { background: #fff; } main { width: auto; margin: 0; border: 0; padding: 0; } }
              @page { margin: 12mm; }
            </style>
            """);
        builder.AppendLine("</head>");
        builder.AppendLine("<body>");
        builder.AppendLine("<main>");
    }

    private static void End(StringBuilder builder, string? footer = null)
    {
        builder.Append("<footer>").Append(Encode(footer ?? "Generated from the posted accounting record. No external resources are required to print this document.")).AppendLine("</footer>");
        builder.AppendLine("</main>");
        builder.AppendLine("</body>");
        builder.AppendLine("</html>");
    }

    private static void AppendHeader(
        StringBuilder builder,
        string label,
        string number,
        string status,
        int version,
        string notice)
    {
        builder.AppendLine("<header>");
        builder.AppendLine("<div>");
        builder.Append("<p class=\"eyebrow\">").Append(Encode(label)).AppendLine("</p>");
        builder.Append("<h1>").Append(Encode(number)).AppendLine("</h1>");
        builder.AppendLine("</div>");
        builder.Append("<div class=\"status\">").Append(Encode(status)).Append(" · v").Append(version.ToString(CultureInfo.InvariantCulture)).AppendLine("</div>");
        builder.AppendLine("</header>");
        builder.Append("<p class=\"notice\">").Append(Encode(notice)).AppendLine("</p>");
    }

    private static void AppendParties(
        StringBuilder builder,
        LegalEntitySnapshot entity,
        string counterpartyLabel,
        Guid counterpartyId,
        BusinessPartnerSnapshot? party,
        string? partyTaxRegistration)
    {
        builder.AppendLine("<section class=\"parties\">");
        builder.AppendLine("<div class=\"card\">");
        builder.AppendLine("<h3>Legal entity</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(EntityName(entity))).AppendLine("</p>");
        if (!string.IsNullOrWhiteSpace(entity.RegisteredAddress))
        {
            builder.Append("<p class=\"instructions\">").Append(Encode(entity.RegisteredAddress)).AppendLine("</p>");
        }
        builder.Append("<p class=\"sub\">Tax registration: ").Append(Encode(OrDash(entity.TaxRegistrationNumber))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">VAT registered: ").Append(entity.IsVatRegistered ? "Yes" : "No").AppendLine("</p>");
        builder.AppendLine("</div>");
        builder.AppendLine("<div class=\"card\">");
        builder.Append("<h3>").Append(Encode(counterpartyLabel)).AppendLine("</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(PartyName(party, counterpartyId))).AppendLine("</p>");
        if (party is not null)
        {
            builder.Append("<p class=\"sub\">Partner code: ").Append(Encode(OrDash(party.Code))).AppendLine("</p>");
        }
        builder.Append("<p class=\"sub\">Tax registration: ").Append(Encode(OrDash(partyTaxRegistration))).AppendLine("</p>");
        builder.AppendLine("</div>");
        builder.AppendLine("</section>");
    }

    private static void AppendFacts(StringBuilder builder, params (string Label, string? Value)[] facts)
    {
        builder.AppendLine("<section class=\"facts\">");
        foreach (var (label, value) in facts)
        {
            builder.AppendLine("<div class=\"fact\">");
            builder.Append("<span>").Append(Encode(label)).AppendLine("</span>");
            builder.Append("<strong>").Append(Encode(OrDash(value))).AppendLine("</strong>");
            builder.AppendLine("</div>");
        }
        builder.AppendLine("</section>");
    }

    private static void AppendItemCells(StringBuilder builder, Guid? itemId, IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        if (itemId is not { } id)
        {
            builder.AppendLine("<td class=\"mono\">—</td>");
            builder.AppendLine("<td>—</td>");
            return;
        }

        builder.Append("<td class=\"mono\">").Append(Encode(items.TryGetValue(id, out var item) ? item.Code : id.ToString())).AppendLine("</td>");
        builder.Append("<td>").Append(Encode(items.TryGetValue(id, out var named) ? named.Name : "")).AppendLine("</td>");
    }

    private static void AppendTaxBreakdown(
        StringBuilder builder,
        IEnumerable<(string Code, decimal? Rate, decimal Taxable, decimal Tax)> values,
        string currency,
        string heading = "Tax breakdown",
        string codeHeader = "Tax code",
        string rateHeader = "Rate",
        string taxableHeader = "Taxable amount",
        string taxHeader = "Tax amount")
    {
        var rows = values
            .GroupBy(x => (x.Code, x.Rate))
            .Select(group => (
                Code: group.Key.Code,
                Rate: group.Key.Rate,
                Taxable: Amounts.RoundMoney(group.Sum(x => x.Taxable)),
                Tax: Amounts.RoundMoney(group.Sum(x => x.Tax))))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ThenBy(x => x.Rate)
            .ToList();

        if (rows.Count == 0)
        {
            return;
        }

        builder.Append("<h2>").Append(Encode(heading)).AppendLine("</h2>");
        builder.AppendLine("<table>");
        builder.Append("<thead><tr><th>").Append(Encode(codeHeader)).Append("</th><th class=\"num\">").Append(Encode(rateHeader))
            .Append("</th><th class=\"num\">").Append(Encode(taxableHeader)).Append("</th><th class=\"num\">").Append(Encode(taxHeader)).AppendLine("</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var row in rows)
        {
            builder.AppendLine("<tr>");
            builder.Append("<td>").Append(Encode(row.Code)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(TaxRate(row.Rate))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(row.Taxable, currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(row.Tax, currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
    }

    private static void AppendTotals(StringBuilder builder, params (string Label, string Value)[] values)
    {
        builder.AppendLine("<section class=\"totals\">");
        builder.AppendLine("<dl>");
        foreach (var (label, value) in values)
        {
            builder.Append("<div><dt>").Append(Encode(label)).Append("</dt><dd>").Append(Encode(value)).AppendLine("</dd></div>");
        }
        builder.AppendLine("</dl>");
        builder.AppendLine("</section>");
    }

    private static void AppendSignatures(StringBuilder builder, string left, string right, string hint = "Name / signature / date")
    {
        builder.AppendLine("<section class=\"signatures\">");
        builder.Append("<div class=\"signature\"><strong>").Append(Encode(left)).Append("</strong>").Append(Encode(hint)).AppendLine("</div>");
        builder.Append("<div class=\"signature\"><strong>").Append(Encode(right)).Append("</strong>").Append(Encode(hint)).AppendLine("</div>");
        builder.AppendLine("</section>");
    }

    private static string EntityName(LegalEntitySnapshot entity) =>
        string.IsNullOrWhiteSpace(entity.LegalEntityName) ? entity.LegalEntityId.ToString() : entity.LegalEntityName;

    private static string PartyName(BusinessPartnerSnapshot? party, Guid partyId) =>
        party is null ? partyId.ToString() : $"{party.Code} · {party.Name}";

    private static string TaxRate(decimal? rate) =>
        rate is null
            ? "—"
            : $"{(rate.Value * 100m).ToString("0.####", CultureInfo.InvariantCulture)}%";

    private static string Money(decimal amount, string currency) =>
        $"{Format.MoneyValue(amount)} {currency}";

    private static string Date(DateOnly? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";

    private static string Timestamp(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) ?? "—";

    private static string OrDash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;

    private static string Encode(string? value) =>
        WebUtility.HtmlEncode(value ?? "");
}
