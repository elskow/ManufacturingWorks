namespace ManufacturingWorks.Platform.Tenancy;

internal static class DocumentSeriesProvisioning
{
    private static readonly (string Module, string DocumentType, string Prefix, bool Financial)[] Types =
    [
        ("Inventory", "goods_receipt", "GRN", false),
        ("Inventory", "goods_issue", "GIN", false),
        ("Inventory", "stock_transfer", "TRF", false),
        ("Inventory", "stock_adjustment", "ADJ", false),
        ("Inventory", "cycle_count", "CC", false),
        ("Inventory", "pick_task", "PICK", false),
        ("Procurement", "purchase_requisition", "PRQ", false),
        ("Procurement", "purchase_order", "PO", false),
        ("Procurement", "rfq", "RFQ", false),
        ("Procurement", "purchase_return", "PRT", false),
        ("Sales", "quotation", "QTN", false),
        ("Sales", "sales_order", "SO", false),
        ("Sales", "delivery", "DO", false),
        ("Sales", "shipment", "SHP", false),
        ("Sales", "pick_task", "PICK", false),
        ("Sales", "pack_record", "PKG", false),
        ("Sales", "sales_return", "SRT", false),
        ("Manufacturing", "production_order", "PRO", false),
        ("Manufacturing", "material_return", "MRT", false),
        ("Accounting", "journal_entry", "MJ", true),
        ("Accounting", "supplier_invoice", "PI", true),
        ("Accounting", "customer_invoice", "SI", true),
        ("Accounting", "payment", "PAY", true),
        ("Accounting", "payment_instruction", "PINT", false),
        ("Accounting", "receipt", "RCP", true),
        ("Accounting", "customer_credit_note", "CRN", true),
        ("Accounting", "supplier_credit_note", "SCN", true),
        ("Accounting", "supplier_debit_note", "SDN", true),
        ("Accounting", "tax_invoice", "FKT", true),
        ("Quality", "inspection_plan", "QLP", false),
        ("Quality", "inspection", "QIN", false),
        ("Quality", "nonconformance", "QNC", false),
        ("Quality", "corrective_action", "QCA", false),
        ("Quality", "certificate_of_analysis", "COA", false),
    ];

    internal static int Year(string timeZone, DateTimeOffset now) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? TimeZoneInfo.ConvertTime(now, zone).Year
            : now.Year;

    internal static IEnumerable<DocumentSeries> BuildSeries(Guid tenantId, Guid legalEntityId, int year)
    {
        foreach (var (module, documentType, prefix, financial) in Types)
        {
            yield return new DocumentSeries
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = legalEntityId,
                Version = 1,
                Module = module,
                DocumentType = documentType,
                Prefix = prefix,
                Year = year,
                NextNumber = 1,
                Financial = financial,
            };
        }
    }

    internal static bool TryGetDefault(string module, string documentType, out string prefix, out bool financial)
    {
        foreach (var (candidateModule, candidateDocumentType, candidatePrefix, candidateFinancial) in Types)
        {
            if (string.Equals(candidateModule, module, StringComparison.Ordinal)
                && string.Equals(candidateDocumentType, documentType, StringComparison.Ordinal))
            {
                prefix = candidatePrefix;
                financial = candidateFinancial;
                return true;
            }
        }

        prefix = "";
        financial = false;
        return false;
    }
}
