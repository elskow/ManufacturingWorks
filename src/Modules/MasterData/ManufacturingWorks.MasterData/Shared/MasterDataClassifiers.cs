using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal static class ItemTypes
{
    internal const string RawMaterial = "raw_material";
    internal const string Packaging = "packaging";
    internal const string Component = "component";
    internal const string SemiFinished = "semi_finished";
    internal const string FinishedGood = "finished_good";
    internal const string Consumable = "consumable";
    internal const string Service = "service";
    internal const string NonStock = "non_stock";

    internal static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        RawMaterial,
        Packaging,
        Component,
        SemiFinished,
        FinishedGood,
        Consumable,
        Service,
        NonStock,
    };
}

internal static class TrackingPolicies
{
    internal const string None = "none";
    internal const string Lot = "lot";
    internal const string Serial = "serial";

    internal static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        None,
        Lot,
        Serial,
    };
}

internal static class ReceiptStockStatuses
{
    internal const string Available = "available";
    internal const string QualityHold = "quality_hold";

    internal static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Available,
        QualityHold,
    };
}

internal static class PriceSources
{
    internal const string PriceList = "price_list";
    internal const string ItemBase = "item_base";
    internal const string Supplier = "supplier";
    internal const string ItemDefault = "item_default";
}

internal static class AddressRoles
{
    internal const string Billing = "billing";
    internal const string Shipping = "shipping";
    internal const string Registered = "registered";
}

internal static class TaxTypes
{
    internal const string Vat = "VAT";
    internal const string Excise = "EXCISE";
    internal const string Other = "OTHER";
    internal const string Npwp = "NPWP";
    internal const string Nik = "NIK";

    internal static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Vat,
        Excise,
        Other,
        Npwp,
        Nik,
    };
}

internal static class DueDateRules
{
    internal const string InvoiceDate = "invoice_date";
    internal const string EndOfMonth = "end_of_month";
}

internal static class MasterDataRejections
{
    internal const string ItemInUse = "MASTERDATA_ITEM_IN_USE";
    internal const string TrackingPolicyLocked = "MASTERDATA_TRACKING_POLICY_LOCKED";
    internal const string ConversionRoundtripMismatch = "MASTERDATA_CONVERSION_ROUNDTRIP_MISMATCH";
}

