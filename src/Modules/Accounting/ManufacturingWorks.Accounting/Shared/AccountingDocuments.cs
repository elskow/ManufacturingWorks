using System.Globalization;
using System.Net;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;

namespace ManufacturingWorks.Accounting;

internal static class AccountingDocuments
{
    private static readonly (string Label, string? Class)[] InvoiceColumnsEn =
    [
        ("#", "num"), ("Item code", "mono"), ("Item name", null), ("Description", null),
        ("Quantity", "num"), ("UOM", null), ("Unit price", "num"), ("Tax code", null),
        ("Tax rate", "num"), ("Net", "num"), ("Tax", "num"), ("Gross", "num")
    ];

    private static readonly (string Label, string? Class)[] InvoiceColumnsId =
    [
        ("#", "num"), ("Kode Barang/Jasa", "mono"), ("Nama Barang/Jasa", null), ("Deskripsi", null),
        ("Jumlah", "num"), ("Satuan", null), ("Harga Satuan", "num"), ("Kode Pajak", null),
        ("Tarif Pajak", "num"), ("DPP", "num"), ("PPN", "num"), ("Total", "num")
    ];

    private static readonly (string Label, string? Class)[] CreditNoteColumns =
    [
        ("#", "num"), ("Item code", "mono"), ("Item name", null), ("Description", null),
        ("Quantity", "num"), ("UOM", null), ("Unit price", "num"), ("Tax code", null),
        ("Net", "num"), ("Tax", "num"), ("Gross", "num")
    ];

    internal static string CustomerInvoice(
        CustomerInvoice invoice,
        IReadOnlyList<CustomerInvoiceLine> lines,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? customer,
        IReadOnlyDictionary<Guid, ItemSnapshot> items) =>
        RenderDocument(
            $"Tax invoice {invoice.Number}", "en", "Tax invoice", invoice.Number, invoice.Status, invoice.Version,
            "Posted customer invoice.",
            b => AppendParties(b, legalEntity, "Customer / buyer", invoice.CustomerId, customer, invoice.TaxRegistration),
            [
                ("Invoice date", Date(invoice.InvoiceDate)),
                ("Due date", Date(invoice.DueDate)),
                ("Payment terms", invoice.PaymentTermsCode),
                ("Delivery", invoice.DeliveryNumber),
                ("Posted at", Timestamp(invoice.PostedAt)),
                ("Currency", invoice.Currency)
            ],
            "Invoice lines",
            InvoiceColumnsEn,
            lines.OrderBy(x => x.LineNo).Select(l => InvoiceLineRow(l.LineNo, l.ItemId, l.Description, l.Quantity, l.Uom, l.UnitPrice, l.TaxCode, l.TaxRate, l.NetAmount, l.TaxAmount, l.GrossAmount, invoice.Currency, items)),
            lines.Select(l => (l.TaxCode, (decimal?)l.TaxRate, l.NetAmount, l.TaxAmount)),
            invoice.Currency,
            [("Net", Money(invoice.NetAmount, invoice.Currency)), ("Tax", Money(invoice.TaxAmount, invoice.Currency)), ("Gross", Money(invoice.GrossAmount, invoice.Currency)), ("Outstanding", Money(invoice.OpenAmount, invoice.Currency))],
            "Issued by", "Customer acknowledgement");

    internal static string CustomerCreditNote(
        CustomerCreditNote note,
        IReadOnlyList<CustomerCreditNoteLine> lines,
        CustomerInvoice? originalInvoice,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? customer,
        IReadOnlyDictionary<Guid, ItemSnapshot> items) =>
        RenderDocument(
            $"Credit note {note.Number}", "en", "Credit note", note.Number, note.Status, note.Version,
            "Posted customer credit note.",
            b => AppendParties(b, legalEntity, "Customer / buyer", note.CustomerId, customer, originalInvoice?.TaxRegistration),
            [
                ("Credit date", Date(note.CreditDate)),
                ("Corrects invoice", originalInvoice?.Number ?? note.CorrectsInvoiceId.ToString()),
                ("Original invoice date", Date(originalInvoice?.InvoiceDate)),
                ("Reason", note.Reason),
                ("Posted at", Timestamp(note.PostedAt)),
                ("Currency", note.Currency)
            ],
            "Credit note lines",
            CreditNoteColumns,
            lines.OrderBy(x => x.LineNo).Select(l =>
            {
                var (code, name) = ItemCells(l.ItemId, items);
                return new[]
                {
                    l.LineNo.ToString(CultureInfo.InvariantCulture), code, name, l.Description,
                    l.Quantity is { } q ? Format.QuantityValue(q) : "—", OrDash(l.Uom),
                    l.UnitPrice is { } p ? Money(p, note.Currency) : "—", OrDash(l.TaxCode),
                    Money(l.NetAmount, note.Currency), Money(l.TaxAmount, note.Currency), Money(l.GrossAmount, note.Currency)
                };
            }),
            lines.Select(l => (l.TaxCode ?? "—", (decimal?)null, l.NetAmount, l.TaxAmount)),
            note.Currency,
            [("Net", Money(note.NetAmount, note.Currency)), ("Tax", Money(note.TaxAmount, note.Currency)), ("Gross", Money(note.GrossAmount, note.Currency))],
            "Issued by", "Customer acknowledgement");

    internal static string SupplierInvoice(
        SupplierInvoice invoice,
        IReadOnlyList<SupplierInvoiceLine> lines,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? supplier,
        IReadOnlyDictionary<Guid, ItemSnapshot> items) =>
        RenderDocument(
            $"Supplier invoice {invoice.Number}", "en", "Supplier invoice", invoice.Number, invoice.Status, invoice.Version,
            "Posted supplier invoice record.",
            b => AppendParties(b, legalEntity, "Supplier", invoice.SupplierId, supplier, null),
            [
                ("Supplier invoice number", invoice.SupplierInvoiceNumber),
                ("Invoice date", Date(invoice.InvoiceDate)),
                ("Due date", Date(invoice.DueDate)),
                ("Payment terms", invoice.PaymentTermsCode),
                ("Posted at", Timestamp(invoice.PostedAt)),
                ("Currency", invoice.Currency)
            ],
            "Invoice lines",
            InvoiceColumnsEn,
            lines.OrderBy(x => x.LineNo).Select(l => InvoiceLineRow(l.LineNo, l.ItemId, l.Description, l.Quantity, l.Uom, l.UnitPrice, l.TaxCode, l.TaxRate, l.NetAmount, l.TaxAmount, l.GrossAmount, invoice.Currency, items)),
            lines.Select(l => (l.TaxCode, (decimal?)l.TaxRate, l.NetAmount, l.TaxAmount)),
            invoice.Currency,
            [("Net", Money(invoice.NetAmount, invoice.Currency)), ("Tax", Money(invoice.TaxAmount, invoice.Currency)), ("Gross", Money(invoice.GrossAmount, invoice.Currency)), ("Outstanding", Money(invoice.OpenAmount, invoice.Currency))],
            "Recorded by", "Approved by");

    internal static string TaxInvoice(
        TaxInvoice invoice,
        IReadOnlyList<TaxInvoiceLine> lines,
        LegalEntitySnapshot legalEntity,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var id = string.Equals(legalEntity.CountryCode, "ID", StringComparison.OrdinalIgnoreCase);
        return RenderDocument(
            $"{(id ? "Faktur Pajak" : "Tax invoice")} {invoice.Number}",
            id ? "id-ID" : "en",
            id ? "Faktur Pajak" : "Tax invoice",
            invoice.Number,
            invoice.Status,
            invoice.Version,
            id
                ? "Salinan cetak Faktur Pajak. Gunakan ekspor e-Faktur/Coretax untuk menyiapkan data pelaporan; dokumen ini bukan pengiriman otomatis."
                : "Printable tax invoice copy. Use the e-Faktur/Coretax export for reporting preparation; this document is not an automatic submission.",
            b => AppendTaxInvoiceParties(b, legalEntity, invoice, id),
            [
                (id ? "Tanggal Faktur" : "Issue date", Date(invoice.IssueDate)),
                (id ? "Kode Transaksi" : "Transaction code", invoice.TransactionCode),
                (id ? "Mata Uang" : "Currency", invoice.Currency),
                (id ? "Diterbitkan pada" : "Issued at", Timestamp(invoice.IssuedAt)),
                ("Status", invoice.Status)
            ],
            id ? "Baris Faktur" : "Invoice lines",
            id ? InvoiceColumnsId : InvoiceColumnsEn,
            lines.OrderBy(x => x.LineNo).Select(l => InvoiceLineRow(l.LineNo, l.ItemId, l.Description, l.Quantity, l.Uom, l.UnitPrice, l.TaxCode, l.TaxRate, l.NetAmount, l.TaxAmount, l.GrossAmount, invoice.Currency, items)),
            lines.Select(l => (l.TaxCode, (decimal?)l.TaxRate, l.NetAmount, l.TaxAmount)),
            invoice.Currency,
            [(id ? "DPP" : "Net", Money(invoice.NetAmount, invoice.Currency)), (id ? "PPN" : "Tax", Money(invoice.TaxAmount, invoice.Currency)), (id ? "Total" : "Gross", Money(invoice.GrossAmount, invoice.Currency))],
            id ? "Penerbit" : "Issued by",
            id ? "Pembeli" : "Customer acknowledgement",
            id ? "Nama / tanda tangan / tanggal" : "Name / signature / date",
            id ? "Dihasilkan dari catatan Faktur Pajak yang tersimpan. Tidak memerlukan sumber daya eksternal untuk dicetak." : null,
            id ? "Rincian Pajak" : "Tax breakdown",
            id ? "Kode Pajak" : "Tax code",
            id ? "Tarif" : "Rate",
            id ? "DPP" : "Taxable amount",
            id ? "Nilai Pajak" : "Tax amount");
    }

    private static string RenderDocument(
        string title,
        string language,
        string eyebrow,
        string number,
        string status,
        int version,
        string notice,
        Action<StringBuilder> renderParties,
        IReadOnlyList<(string Label, string? Value)> facts,
        string linesHeading,
        IReadOnlyList<(string Label, string? Class)> columns,
        IEnumerable<IReadOnlyList<string>> rows,
        IEnumerable<(string Code, decimal? Rate, decimal Taxable, decimal Tax)> taxValues,
        string currency,
        IReadOnlyList<(string Label, string Value)> totals,
        string signLeft,
        string signRight,
        string signHint = "Name / signature / date",
        string? footer = null,
        string taxHeading = "Tax breakdown",
        string codeHeader = "Tax code",
        string rateHeader = "Rate",
        string taxableHeader = "Taxable amount",
        string taxHeader = "Tax amount")
    {
        var builder = new StringBuilder();
        Begin(builder, title, language);
        builder.AppendLine("<header><div>");
        builder.Append("<p class=\"eyebrow\">").Append(Encode(eyebrow)).AppendLine("</p>");
        builder.Append("<h1>").Append(Encode(number)).AppendLine("</h1>");
        builder.Append("</div><div class=\"status\">").Append(Encode(status)).Append(" · v").Append(version.ToString(CultureInfo.InvariantCulture)).AppendLine("</div></header>");
        builder.Append("<p class=\"notice\">").Append(Encode(notice)).AppendLine("</p>");
        renderParties(builder);
        builder.AppendLine("<section class=\"facts\">");
        foreach (var (label, value) in facts)
        {
            builder.Append("<div class=\"fact\"><span>").Append(Encode(label)).Append("</span><strong>").Append(Encode(OrDash(value))).AppendLine("</strong></div>");
        }
        builder.AppendLine("</section>");
        AppendTable(builder, linesHeading, columns, rows);
        AppendTaxBreakdown(builder, taxValues, currency, taxHeading, codeHeader, rateHeader, taxableHeader, taxHeader);
        builder.AppendLine("<section class=\"totals\"><dl>");
        foreach (var (label, value) in totals)
        {
            builder.Append("<div><dt>").Append(Encode(label)).Append("</dt><dd>").Append(Encode(value)).AppendLine("</dd></div>");
        }
        builder.AppendLine("</dl></section>");
        builder.AppendLine("<section class=\"signatures\">");
        builder.Append("<div class=\"signature\"><strong>").Append(Encode(signLeft)).Append("</strong>").Append(Encode(signHint)).AppendLine("</div>");
        builder.Append("<div class=\"signature\"><strong>").Append(Encode(signRight)).Append("</strong>").Append(Encode(signHint)).AppendLine("</div>");
        builder.AppendLine("</section>");
        builder.Append("<footer>").Append(Encode(footer ?? "Generated from the posted accounting record. No external resources are required to print this document.")).AppendLine("</footer>");
        builder.AppendLine("</main></body></html>");
        return builder.ToString();
    }

    private static string[] InvoiceLineRow(
        int lineNo,
        Guid? itemId,
        string? description,
        decimal quantity,
        string uom,
        decimal unitPrice,
        string taxCode,
        decimal? taxRate,
        decimal netAmount,
        decimal taxAmount,
        decimal grossAmount,
        string currency,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var (code, name) = ItemCells(itemId, items);
        return
        [
            lineNo.ToString(CultureInfo.InvariantCulture), code, name, OrDash(description),
            Format.QuantityValue(quantity), uom, Money(unitPrice, currency), taxCode,
            TaxRate(taxRate), Money(netAmount, currency), Money(taxAmount, currency), Money(grossAmount, currency)
        ];
    }

    private static (string Code, string Name) ItemCells(Guid? itemId, IReadOnlyDictionary<Guid, ItemSnapshot> items) =>
        itemId is { } id
            ? (items.TryGetValue(id, out var item) ? item.Code : id.ToString(), items.TryGetValue(id, out var named) ? named.Name : "")
            : ("—", "—");

    private static void AppendTable(
        StringBuilder builder,
        string heading,
        IReadOnlyList<(string Label, string? Class)> columns,
        IEnumerable<IReadOnlyList<string>> rows)
    {
        builder.Append("<h2>").Append(Encode(heading)).AppendLine("</h2><table><thead><tr>");
        foreach (var (label, css) in columns)
        {
            var headerClass = css == "num" ? " class=\"num\"" : "";
            builder.Append("<th").Append(headerClass).Append('>').Append(Encode(label)).Append("</th>");
        }
        builder.AppendLine("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            builder.Append("<tr>");
            for (var i = 0; i < columns.Count; i++)
            {
                var cellClass = columns[i].Class is { } css ? $" class=\"{css}\"" : "";
                builder.Append("<td").Append(cellClass).Append('>').Append(Encode(row[i])).Append("</td>");
            }
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody></table>");
    }

    private static void AppendTaxBreakdown(
        StringBuilder builder,
        IEnumerable<(string Code, decimal? Rate, decimal Taxable, decimal Tax)> values,
        string currency,
        string heading,
        string codeHeader,
        string rateHeader,
        string taxableHeader,
        string taxHeader)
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
            .Select(r => (IReadOnlyList<string>)[r.Code, TaxRate(r.Rate), Money(r.Taxable, currency), Money(r.Tax, currency)])
            .ToList();

        if (rows.Count > 0)
        {
            AppendTable(builder, heading, [(codeHeader, null), (rateHeader, "num"), (taxableHeader, "num"), (taxHeader, "num")], rows);
        }
    }

    private static void AppendParties(
        StringBuilder builder,
        LegalEntitySnapshot entity,
        string counterpartyLabel,
        Guid counterpartyId,
        BusinessPartnerSnapshot? party,
        string? partyTaxRegistration)
    {
        builder.AppendLine("<section class=\"parties\"><div class=\"card\"><h3>Legal entity</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(EntityName(entity))).AppendLine("</p>");
        if (!string.IsNullOrWhiteSpace(entity.RegisteredAddress))
        {
            builder.Append("<p class=\"instructions\">").Append(Encode(entity.RegisteredAddress)).AppendLine("</p>");
        }
        builder.Append("<p class=\"sub\">Tax registration: ").Append(Encode(OrDash(entity.TaxRegistrationNumber))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">VAT registered: ").Append(entity.IsVatRegistered ? "Yes" : "No").AppendLine("</p></div>");
        builder.Append("<div class=\"card\"><h3>").Append(Encode(counterpartyLabel)).AppendLine("</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(PartyName(party, counterpartyId))).AppendLine("</p>");
        if (party is not null)
        {
            builder.Append("<p class=\"sub\">Partner code: ").Append(Encode(OrDash(party.Code))).AppendLine("</p>");
        }
        builder.Append("<p class=\"sub\">Tax registration: ").Append(Encode(OrDash(partyTaxRegistration))).AppendLine("</p></div></section>");
    }

    private static void AppendTaxInvoiceParties(StringBuilder builder, LegalEntitySnapshot entity, TaxInvoice invoice, bool id)
    {
        builder.AppendLine("<section class=\"parties\"><div class=\"card\">");
        builder.Append("<h3>").Append(Encode(id ? "Penjual" : "Seller")).AppendLine("</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(EntityName(entity))).AppendLine("</p>");
        if (!string.IsNullOrWhiteSpace(invoice.SellerRegisteredAddress))
        {
            builder.Append("<p class=\"instructions\">").Append(Encode(invoice.SellerRegisteredAddress)).AppendLine("</p>");
        }
        builder.Append("<p class=\"sub\">").Append(Encode(id ? "NPWP/NIK: " : "Tax identity: ")).Append(Encode(TaxIdentity(invoice.SellerTaxRegistrationType, invoice.SellerTaxRegistrationNumber))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">").Append(Encode(id ? "Kode kantor pajak: " : "Tax office code: ")).Append(Encode(OrDash(invoice.SellerTaxOfficeCode))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">").Append(Encode(id ? "Status PKP: " : "VAT registered: ")).Append(invoice.SellerIsVatRegistered ? (id ? "Ya" : "Yes") : (id ? "Tidak" : "No")).AppendLine("</p></div>");
        builder.Append("<div class=\"card\"><h3>").Append(Encode(id ? "Pembeli" : "Buyer")).AppendLine("</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(OrDash(invoice.BuyerName))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">").Append(Encode(id ? "NPWP/NIK: " : "Tax identity: ")).Append(Encode(TaxIdentity(invoice.BuyerTaxRegistrationType, invoice.BuyerTaxRegistrationNumber))).AppendLine("</p></div></section>");
    }

    private static void Begin(StringBuilder builder, string title, string language)
    {
        builder.Append("<!DOCTYPE html><html lang=\"").Append(Encode(language)).AppendLine("\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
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
            </head><body><main>
            """);
    }

    private static string TaxIdentity(string? type, string? number) =>
        string.IsNullOrWhiteSpace(number) ? "—" : string.IsNullOrWhiteSpace(type) ? number : $"{type} {number}";

    private static string EntityName(LegalEntitySnapshot entity) =>
        string.IsNullOrWhiteSpace(entity.LegalEntityName) ? entity.LegalEntityId.ToString() : entity.LegalEntityName;

    private static string PartyName(BusinessPartnerSnapshot? party, Guid partyId) =>
        party is null ? partyId.ToString() : $"{party.Code} · {party.Name}";

    private static string TaxRate(decimal? rate) =>
        rate is null ? "—" : $"{(rate.Value * 100m).ToString("0.####", CultureInfo.InvariantCulture)}%";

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
