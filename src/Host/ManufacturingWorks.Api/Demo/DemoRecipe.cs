using System.Globalization;

namespace ManufacturingWorks.Api.Demo;

internal sealed record ItemRecipe(
    string Code,
    string Name,
    string ItemType,
    string Uom,
    string TrackingPolicy);

internal sealed record ItemSettingRecipe(
    string ItemCode,
    bool Purchasable,
    bool Sellable,
    bool StockManaged,
    string TaxCode);

internal sealed record TaxCodeRecipe(string Code, decimal Rate, string Kind);

internal sealed record PaymentTermRecipe(string Code, string Name, int NetDays);

internal sealed record PartnerRecipe(
    string Code,
    string Name,
    string CountryCode,
    bool IsCustomer,
    bool IsSupplier,
    int Entity,
    decimal? CreditLimit,
    string? PaymentTermCode,
    string AddressLine,
    string City,
    string PostalCode,
    string ContactName,
    string ContactEmail,
    string ContactPhone,
    string ContactRole);

internal sealed record QualityCharacteristicRecipe(
    string Code,
    string Uom,
    string LowerLimit,
    string UpperLimit,
    int Precision,
    string MeasuredValue);

internal sealed record QualityPlanRecipe(
    string ItemCode,
    string SourceType,
    string SamplingRule,
    List<QualityCharacteristicRecipe> Characteristics);

internal sealed record UomConversionRecipe(
    string ItemCode,
    string BaseUom,
    string AlternateUom,
    string Factor);

internal sealed record TaxRegistrationRecipe(
    string PartnerCode,
    string CountryCode,
    string TaxType,
    string Number);

internal sealed record PurchaseRecipe(
    string RequisitionKey,
    string SupplierCode,
    string ItemCode,
    decimal Quantity,
    decimal UnitPrice,
    string Uom,
    decimal? ReceiptQuantity,
    bool Invoice,
    bool Pay,
    bool Close,
    string? LotPrefix,
    decimal ScrapQuantity = 0m,
    string QualityOutcome = "pass");

internal sealed record PurchaseReturnRecipe(
    string RequisitionKey,
    string ItemCode,
    decimal Quantity,
    string Uom,
    string ReasonCode);

internal sealed record OpenRfqRecipe(
    string RequisitionKey,
    string ItemCode,
    decimal Quantity,
    string Uom,
    int Entity,
    List<string> InvitedSupplierCodes,
    string QuotedSupplierCode,
    decimal QuotedUnitPrice);

internal sealed record RfqPurchaseRecipe(
    string RequisitionKey,
    string SupplierCode,
    string ItemCode,
    decimal Quantity,
    decimal UnitPrice,
    string Uom,
    int Entity);

internal sealed record DepartmentRecipe(string EntityKey, string Code, string Name, string CostCenter);

internal sealed record WorkCenterRecipe(
    string Code,
    string Name,
    decimal LaborRate,
    decimal MachineRate,
    decimal OverheadPercent);

internal sealed record BomRecipe(string ItemCode, decimal Quantity);

internal sealed record OperationRecipe(
    int Sequence,
    string WorkCenterCode,
    int SetupMinutes,
    decimal RunTimeMinutesPerUnit);

internal sealed record ProductionDefinitionRecipe(
    string Code,
    string Name,
    string ItemCode,
    List<BomRecipe> Inputs,
    List<OperationRecipe> Operations);

internal sealed record ProductionRecipe(
    string DefinitionCode,
    decimal Quantity,
    int StartOffset,
    int FinishOffset,
    string Stage);

internal sealed record SalesRecipe(
    string CustomerCode,
    string ItemCode,
    decimal Quantity,
    decimal UnitPrice,
    int RequestedOffset,
    string Stage,
    int Entity);

internal sealed record DraftQuotationRecipe(
    string CustomerCode,
    string ItemCode,
    decimal Quantity,
    decimal UnitPrice,
    int RequestedOffset,
    int Entity);

internal sealed record SalesReturnRecipe(
    string CustomerCode,
    decimal Quantity,
    bool Authorize,
    string Reason);

internal sealed record CustomerCreditNoteRecipe(
    string CustomerCode,
    string ItemCode,
    decimal Quantity,
    decimal UnitPrice,
    string Reason,
    string Description);

internal sealed record InspectionScenarioRecipe(
    string Key,
    string ItemCode,
    string SourceType,
    decimal Quantity,
    string Uom,
    string? CharacteristicCode,
    string? MeasuredValue);

internal sealed record CorrectiveActionRecipe(
    string Key,
    string RootCause,
    string ActionTaken,
    string VerificationNote,
    bool Close);

internal sealed record StockTransferRecipe(
    string Key,
    string ItemCode,
    decimal Quantity,
    bool Receive);

internal sealed record StockAdjustmentRecipe(
    string Key,
    string ItemCode,
    decimal QuantityDelta,
    string ReasonCode);

internal sealed record CycleCountRecipe(
    string Key,
    string ItemCode,
    decimal Difference,
    bool Post);

internal sealed record BankStatementRecipe(
    decimal OpeningBalance,
    List<BankStatementLineRecipe> Lines);

internal sealed record BankStatementLineRecipe(decimal Amount, string Direction, string Reference);

internal static class DemoRecipe
{
    internal const string CurrencyOne = "IDR";

    internal const string CurrencyTwo = "SGD";

    internal const string BankAccountCode = "1010";

    internal const string PaymentTermsNet30 = "NET30";

    internal static IReadOnlyList<string> Uoms { get; } = ["KG", "PCS", "ROLL", "TON"];

    internal static IReadOnlyList<UomConversionRecipe> UomConversions { get; } =
    [
        new("RM-ALG-1200", "KG", "TON", "0.001"),
        new("RM-STL-0800", "KG", "TON", "0.001"),
        new("RM-PNT-GRY", "KG", "TON", "0.001"),
    ];

    internal static IReadOnlyList<TaxRegistrationRecipe> TaxRegistrations { get; } =
    [
        new("CUST-ARCH", "ID", "VAT", "012345678901001"),
        new("CUST-MEKT", "ID", "VAT", "012345678901002"),
        new("CUST-PRIMA", "ID", "VAT", "012345678901003"),
        new("CUST-SINAR", "ID", "VAT", "012345678901004"),
        new("SUP-ALUM", "ID", "VAT", "012345678901005"),
        new("SUP-STEEL", "ID", "VAT", "012345678901006"),
        new("SUP-PACK", "ID", "VAT", "012345678901007"),
        new("SUP-COAT", "ID", "VAT", "012345678901008"),
        new("CUST-SG01", "SG", "VAT", "M90012345X"),
        new("SUP-SG01", "SG", "VAT", "M90012346Y"),
    ];

    internal static IReadOnlyList<(string Code, string Name)> Categories { get; } =
    [
        ("RAW", "Raw Materials"),
        ("PACK", "Packaging"),
        ("FG", "Finished Goods"),
        ("SVC", "Services"),
    ];

    internal static IReadOnlyList<ItemRecipe> Items { get; } =
    [
        new("RM-ALG-1200", "Aluminium Sheet 1.2 mm", "raw_material", "KG", "lot"),
        new("RM-STL-0800", "Stainless Steel Coil 0.8 mm", "raw_material", "KG", "lot"),
        new("RM-PNT-GRY", "Powder Coat Grey RAL 7035", "raw_material", "KG", "lot"),
        new("PK-BOX-4030", "Carton Box 400×300×200", "packaging", "PCS", "none"),
        new("PK-FILM-500", "Stretch Film 500 mm", "packaging", "ROLL", "none"),
        new("FG-BRK-200", "Wall Bracket 200 mm", "finished_good", "PCS", "lot"),
        new("FG-ENC-6040", "Equipment Enclosure 600×400", "finished_good", "PCS", "lot"),
        new("SV-ASSY-01", "Assembly Service", "service", "PCS", "none"),
    ];

    internal static IReadOnlyList<TaxCodeRecipe> TaxCodesOne { get; } =
    [
        new("PPN11-OUT", 0.11m, "output"),
        new("PPN11-IN", 0.11m, "input"),
        new("NONE-OUT", 0m, "output"),
        new("NONE-IN", 0m, "input"),
    ];

    internal static IReadOnlyList<TaxCodeRecipe> TaxCodesTwo { get; } =
    [
        new("GST9-OUT", 0.09m, "output"),
        new("GST9-IN", 0.09m, "input"),
    ];

    internal static IReadOnlyList<ItemSettingRecipe> SettingsOne { get; } =
    [
        new("RM-ALG-1200", true, false, true, "PPN11-IN"),
        new("RM-STL-0800", true, false, true, "PPN11-IN"),
        new("RM-PNT-GRY", true, false, true, "PPN11-IN"),
        new("PK-BOX-4030", true, false, true, "PPN11-IN"),
        new("PK-FILM-500", true, false, true, "PPN11-IN"),
        new("FG-BRK-200", false, true, true, "PPN11-OUT"),
        new("FG-ENC-6040", false, true, true, "PPN11-OUT"),
        new("SV-ASSY-01", false, true, false, "PPN11-OUT"),
    ];

    internal static IReadOnlyList<ItemSettingRecipe> SettingsTwo { get; } =
    [
        new("RM-ALG-1200", true, false, true, "GST9-IN"),
        new("RM-STL-0800", true, false, true, "GST9-IN"),
        new("RM-PNT-GRY", true, false, true, "GST9-IN"),
        new("PK-BOX-4030", true, false, true, "GST9-IN"),
        new("PK-FILM-500", true, false, true, "GST9-IN"),
        new("FG-BRK-200", false, true, true, "GST9-OUT"),
        new("FG-ENC-6040", false, true, true, "GST9-OUT"),
        new("SV-ASSY-01", false, true, false, "GST9-OUT"),
    ];

    internal static IReadOnlyList<PaymentTermRecipe> PaymentTerms { get; } =
    [
        new("NET30", "Net 30", 30),
        new("NET14", "Net 14", 14),
        new("COD", "Cash on delivery", 1),
    ];

    internal static IReadOnlyList<PartnerRecipe> Partners { get; } =
    [
        new("CUST-ARCH", "Archi Nusantara Studio", "ID", true, false, 1, 1_500_000_000m, "NET30",
            "Jl. Cikini Raya 42", "Jakarta", "10330", "Dewi Larasati", "dewi@archinusantara.co.id", "+62 21 3155 8801", "procurement"),
        new("CUST-MEKT", "Mekanika Tama Engineering", "ID", true, false, 1, 2_000_000_000m, "NET30",
            "Jl. Rungkut Industri 18", "Surabaya", "60293", "Bayu Pratama", "bayu@mekanikatama.co.id", "+62 31 8431 2200", "engineering"),
        new("CUST-PRIMA", "Prima Retail Indonesia", "ID", true, false, 1, 1_000_000_000m, "NET14",
            "Jl. Ahmad Yani 256", "Bandung", "40115", "Rina Kartika", "rina@primaretail.co.id", "+62 22 7204 3311", "buyer"),
        new("CUST-SINAR", "Sinar Konstruksi Nusantara", "ID", true, false, 1, 750_000_000m, "NET30",
            "Jl. Gatot Subroto 77", "Semarang", "50241", "Hendra Wijaya", "hendra@sinarkonstruksi.co.id", "+62 24 8310 4477", "site manager"),
        new("SUP-ALUM", "Aluminium Jaya Sentosa", "ID", false, true, 1, null, "NET30",
            "Kawasan Industri Jababeka II Blok C7", "Cikarang", "17530", "Agus Setiawan", "agus@aluminiumjaya.co.id", "+62 21 8934 5522", "sales"),
        new("SUP-STEEL", "Steel Prima Nusantara", "ID", false, true, 1, null, "NET30",
            "Jl. Industri Raya 12", "Tangerang", "15135", "Siti Nurhaliza", "siti@steelprima.co.id", "+62 21 5521 7788", "sales"),
        new("SUP-PACK", "Kemasan Cemerlang", "ID", false, true, 1, null, "NET30",
            "Jl. Raya Bogor KM 32", "Depok", "16452", "Joko Susilo", "joko@kemasancemerlang.co.id", "+62 21 8742 1100", "sales"),
        new("SUP-COAT", "Coatings Indonesia", "ID", false, true, 1, null, "NET30",
            "Kawasan Industri Pulogadung Blok J5", "Jakarta", "13920", "Fajar Nugroho", "fajar@coatingsindonesia.co.id", "+62 21 4601 2233", "sales"),
        new("CUST-SG01", "Jurong Fabrication Pte Ltd", "SG", true, false, 2, 300_000m, "NET30",
            "8 Jurong East Street 21", "Singapore", "609561", "Lim Wei Ming", "weiming@jurongfab.sg", "+65 6562 1188", "purchasing"),
        new("SUP-SG01", "Singapore Metal Supplies Pte Ltd", "SG", false, true, 2, null, "NET30",
            "22 Tuas Avenue 8", "Singapore", "639245", "Tan Hui Ling", "huiling@sgmetalsupplies.sg", "+65 6861 7744", "sales"),
    ];

    internal static IReadOnlyList<DepartmentRecipe> Departments { get; } =
    [
        new("one", "PROD", "Production", "CC-100"),
        new("one", "PROC", "Procurement", "CC-200"),
        new("one", "QA", "Quality Assurance", "CC-300"),
        new("one", "SALES", "Sales", "CC-400"),
        new("one", "FIN", "Finance", "CC-500"),
        new("two", "PROD", "Production", "CC-100"),
        new("two", "SALES", "Sales", "CC-400"),
    ];

    internal static IReadOnlyList<QualityPlanRecipe> QualityPlans { get; } =
    [
        new("RM-ALG-1200", "goods_receipt", "100%",
            [new("THICKNESS", "mm", "1.1", "1.3", 2, "1.2")]),
        new("RM-STL-0800", "goods_receipt", "100%",
            [new("WIDTH", "mm", "0.7", "0.9", 2, "0.8")]),
        new("RM-PNT-GRY", "goods_receipt", "100%",
            [new("COLOR", "gloss", "0", "5", 0, "4")]),
        new("FG-BRK-200", "production_output", "100%",
            [new("LENGTH", "mm", "199", "201", 0, "200")]),
        new("FG-ENC-6040", "production_output", "100%",
            [
                new("LENGTH", "mm", "599", "601", 0, "600"),
                new("WIDTH", "mm", "399", "401", 0, "400"),
            ]),
    ];

    internal static IReadOnlyList<PurchaseRecipe> Purchases { get; } =
    [
        new("demo-pr-alg", "SUP-ALUM", "RM-ALG-1200", 500m, 45_000m, "KG", 500m, true, true, true, "ALG"),
        new("demo-pr-stl", "SUP-STEEL", "RM-STL-0800", 200m, 28_000m, "KG", 200m, true, false, true, "STL"),
        new("demo-pr-coat", "SUP-COAT", "RM-PNT-GRY", 50m, 65_000m, "KG", 50m, true, false, true, "PNT", 2m),
        new("demo-pr-pack-run", "SUP-PACK", "PK-BOX-4030", 1_000m, 3_500m, "PCS", 400m, false, false, false, null),
        new("demo-pr-qa-extra", "SUP-ALUM", "RM-ALG-1200", 100m, 46_000m, "KG", null, false, false, false, null),
        new("demo-pr-film", "SUP-PACK", "PK-FILM-500", 120m, 42_000m, "ROLL", 120m, false, false, false, null),
        new("demo-pr-qa-hold", "SUP-COAT", "RM-PNT-GRY", 5m, 65_000m, "KG", 5m, false, false, false, "QAH", 0m, "failed_hold"),
        new("demo-pr-qa-dispose", "SUP-STEEL", "RM-STL-0800", 5m, 28_000m, "KG", 5m, false, false, false, "QAD", 0m, "failed_dispose"),
        new("demo-pr-stl-restock", "SUP-STEEL", "RM-STL-0800", 100m, 28_500m, "KG", 100m, false, false, false, "RST"),
    ];

    internal static PurchaseReturnRecipe PurchaseReturn { get; } =
        new("demo-pr-pack-run", "PK-BOX-4030", 10m, "PCS", "DAMAGED");

    internal static OpenRfqRecipe OpenRfq { get; } =
        new("demo-pr-open-rfq", "PK-BOX-4030", 600m, "PCS", 1, ["SUP-PACK", "SUP-COAT"], "SUP-PACK", 3_350m);

    internal static IReadOnlyList<RfqPurchaseRecipe> RfqPurchases { get; } =
    [
        new("demo-pr-pack", "SUP-PACK", "PK-BOX-4030", 500m, 3_400m, "PCS", 1),
        new("demo-pr-pack-sg", "SUP-SG01", "PK-BOX-4030", 100m, 4.20m, "PCS", 2),
    ];

    internal static IReadOnlyList<WorkCenterRecipe> WorkCenters { get; } =
    [
        new("WC-CUT", "Laser Cutting", 85_000m, 120_000m, 10m),
        new("WC-WELD", "MIG Welding", 75_000m, 45_000m, 10m),
        new("WC-PACK", "Packing", 45_000m, 0m, 5m),
    ];

    internal static IReadOnlyList<ProductionDefinitionRecipe> Definitions { get; } =
    [
        new("DEF-BRK", "Wall Bracket 200 mm", "FG-BRK-200",
            [
                new("RM-ALG-1200", 0.8m),
                new("RM-STL-0800", 0.2m),
                new("PK-BOX-4030", 1m),
            ],
            [
                new(10, "WC-CUT", 15, 2.5m),
                new(20, "WC-WELD", 15, 4m),
                new(30, "WC-PACK", 15, 1m),
            ]),
        new("DEF-ENC", "Equipment Enclosure 600×400", "FG-ENC-6040",
            [
                new("RM-STL-0800", 3m),
                new("RM-PNT-GRY", 0.4m),
                new("PK-BOX-4030", 1m),
            ],
            [
                new(10, "WC-CUT", 15, 5m),
                new(20, "WC-WELD", 15, 8m),
                new(30, "WC-PACK", 15, 2m),
            ]),
    ];

    internal static IReadOnlyList<ProductionRecipe> Productions { get; } =
    [
        new("DEF-BRK", 150m, -8, -3, "closed"),
        new("DEF-ENC", 30m, -6, -2, "closed"),
        new("DEF-BRK", 80m, -2, 2, "in_progress"),
        new("DEF-BRK", 50m, 3, 8, "draft"),
        new("DEF-BRK", 25m, -1, 4, "released"),
        new("DEF-ENC", 10m, -4, 0, "completed"),
        new("DEF-ENC", 12m, 2, 6, "cancelled"),
    ];

    internal static IReadOnlyList<SalesRecipe> Sales { get; } =
    [
        new("CUST-ARCH", "FG-BRK-200", 30m, 185_000m, 7, "quotation", 1),
        new("CUST-PRIMA", "FG-ENC-6040", 15m, 1_250_000m, 14, "draft", 1),
        new("CUST-MEKT", "FG-BRK-200", 60m, 175_000m, 10, "confirmed", 1),
        new("CUST-ARCH", "FG-BRK-200", 30m, 185_000m, 7, "reserved", 1),
        new("CUST-SINAR", "FG-BRK-200", 20m, 180_000m, -3, "delivered", 1),
        new("CUST-PRIMA", "FG-ENC-6040", 10m, 1_350_000m, -2, "invoiced", 1),
        new("CUST-MEKT", "FG-ENC-6040", 5m, 1_300_000m, 5, "cancelled", 1),
        new("CUST-ARCH", "FG-BRK-200", 15m, 185_000m, 9, "shipping", 1),
        new("CUST-SG01", "FG-BRK-200", 5m, 280m, 14, "draft", 2),
    ];

    internal static IReadOnlyList<DraftQuotationRecipe> DraftQuotations { get; } =
    [
        new("CUST-SINAR", "FG-ENC-6040", 8m, 1_380_000m, 21, 1),
        new("CUST-SG01", "FG-BRK-200", 4m, 295m, 14, 2),
    ];

    internal static IReadOnlyList<SalesReturnRecipe> SalesReturns { get; } =
    [
        new("CUST-SINAR", 2m, true, "Damaged in transit"),
        new("CUST-PRIMA", 1m, false, "Finish shade differs from the approved sample"),
    ];

    internal static CustomerCreditNoteRecipe CreditNote { get; } =
        new("CUST-PRIMA", "FG-ENC-6040", 1m, 1_350_000m, "Goodwill credit for finish variance", "Goodwill credit for enclosure finish");

    internal static IReadOnlyList<InspectionScenarioRecipe> InspectionScenarios { get; } =
    [
        new("demo-inspection-pending", "FG-ENC-6040", "production_output", 2m, "PCS", null, null),
        new("demo-inspection-progress", "FG-ENC-6040", "production_output", 1m, "PCS", "LENGTH", "600"),
    ];

    internal static IReadOnlyList<CorrectiveActionRecipe> CorrectiveActions { get; } =
    [
        new(
            "demo-pr-qa-hold",
            "Supplier coating batch drifted outside the gloss tolerance.",
            "Added incoming gloss spot checks and notified the supplier.",
            "",
            false),
        new(
            "demo-pr-qa-dispose",
            "Incoming stainless steel width exceeded the tolerance.",
            "Quarantined the coil, moved it to scrap, and tightened receiving checks.",
            "Verified the next incoming coil within width tolerance.",
            true),
    ];

    internal static IReadOnlyList<StockTransferRecipe> StockTransfers { get; } =
    [
        new("demo-transfer-film-completed", "PK-FILM-500", 10m, true),
        new("demo-transfer-film-in-transit", "PK-FILM-500", 5m, false),
    ];

    internal static IReadOnlyList<StockAdjustmentRecipe> StockAdjustments { get; } =
    [
        new("demo-adjustment-boxes-found", "PK-BOX-4030", 5m, "found"),
    ];

    internal static IReadOnlyList<CycleCountRecipe> CycleCounts { get; } =
    [
        new("demo-count-boxes-posted", "PK-BOX-4030", 1m, true),
        new("demo-count-boxes-open", "PK-BOX-4030", 0m, false),
    ];

    internal static decimal PartialCustomerReceipt => 6_000_000m;

    internal static BankStatementRecipe BankStatement { get; } = new(
        5_000_000_000m,
        [
            new(3_996_000m, "in", "SINAR settlement"),
            new(6_000_000m, "in", "PRIMA settlement"),
            new(24_975_000m, "out", "ALUM settlement"),
        ]);

    internal static string LotCode(string prefix, int year) =>
        string.Create(CultureInfo.InvariantCulture, $"{prefix}-{year}-001");
}
