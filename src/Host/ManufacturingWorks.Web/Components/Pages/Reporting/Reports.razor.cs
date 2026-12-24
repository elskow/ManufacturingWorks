using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Reporting;

public partial class Reports
{
    private enum ReportFilter
    {
        None,
        AsOf,
        Period,
        Lot,
    }

    private sealed record ReportDefinition(
        string Key,
        string Title,
        string Description,
        ReportFilter Filter,
        bool SingleEntity,
        bool Statement = false,
        bool WarehouseFilter = false,
        bool ItemFilter = false,
        bool SupplierFilter = false);

    private sealed record ReportColumn(string Header, string Path);

    private sealed record LotOption(Guid Id, string Label);

    private sealed record FilterOption(Guid Id, string Label);

    private static readonly ReportDefinition[] ReportDefinitions =
    [
        new("inventory-balances", "Inventory balances", "On-hand quantity, unit cost, and value per stock key for one legal entity as of a date.", ReportFilter.AsOf, true, WarehouseFilter: true, ItemFilter: true),
        new("inventory-movements", "Inventory movements", "Posted stock movements and running balance over a date range for one legal entity.", ReportFilter.Period, true, WarehouseFilter: true, ItemFilter: true),
        new("stock-aging", "Stock aging and valuation", "Stock buckets by days since last receipt with valuation reconciliation as of a date.", ReportFilter.AsOf, true, WarehouseFilter: true, ItemFilter: true),
        new("stock-card", "Stock card", "Opening, in, out, and closing quantity and value per stock key with source documents over a date range.", ReportFilter.Period, true, WarehouseFilter: true, ItemFilter: true),
        new("expiring-lots", "Expiring lots", "Positive on-hand lots expiring within the expiry window (default 30 days) as of a date.", ReportFilter.AsOf, true, WarehouseFilter: true, ItemFilter: true),
        new("below-minimum", "Below minimum stock", "Items with on-hand quantity below their legal-entity safety stock as of a date.", ReportFilter.AsOf, true, ItemFilter: true),
        new("dead-stock", "Dead stock", "Positive non-scrap stock whose last movement is at least the dead-stock threshold (default 90 days) old as of a date.", ReportFilter.AsOf, true, WarehouseFilter: true, ItemFilter: true),
        new("count-variance", "Count variance", "Posted cycle count lines whose counted quantity differs from projected quantity over a date range.", ReportFilter.Period, true, WarehouseFilter: true, ItemFilter: true),
        new("procurement-spend", "Procurement spend", "Ordered and received value per supplier over a date range.", ReportFilter.Period, false, SupplierFilter: true),
        new("supplier-performance", "Supplier performance", "Posted accepted receipt timeliness per supplier over a date range using the registered KPI definition.", ReportFilter.Period, false, SupplierFilter: true),
        new("open-purchase-orders", "Open purchase orders", "Open purchase order lines with as-of received and invoiced quantities, promised dates, and overdue days as of a date.", ReportFilter.AsOf, false, SupplierFilter: true),
        new("sales-fulfillment", "Sales fulfillment", "Ordered, reserved, delivered, and invoiced quantity per sales order line.", ReportFilter.Period, false),
        new("sales-margin", "Sales margin", "Delivered revenue, cost of goods issued, and gross margin per delivery item over a date range.", ReportFilter.Period, false),
        new("outstanding-invoices", "Outstanding invoices", "Open customer invoice amount and days overdue reconstructed as of a date.", ReportFilter.AsOf, false),
        new("production-output", "Production output", "Output by item and lot or serial, planned versus actual quantities, open orders, yield, and scrap KPI definitions.", ReportFilter.Period, false),
        new("production-variance", "Production variance", "Planned versus consumed material, reported output, accumulated WIP, output value, and closed-order variance per production order.", ReportFilter.Period, false),
        new("production-scrap", "Production scrap", "Scrap and loss quantity and rate by production order, operation, item, and reason over a date range.", ReportFilter.Period, false),
        new("quality-metrics", "Quality metrics", "Inspection pass rate, nonconformances normalized to item base units, and corrective actions per item over a date range.", ReportFilter.Period, false),
        new("quality-reason-pareto", "Quality reason Pareto", "Nonconformance count, quantity, and share by reason code and reporting unit over a date range.", ReportFilter.Period, false),
        new("quality-disposition-outcomes", "Quality disposition outcomes", "Disposition counts and normalized quantities by decision and target stock status over a date range.", ReportFilter.Period, false),
        new("capa-aging", "CAPA aging and overdue", "Open corrective actions as of period end with ages, due dates, and overdue days.", ReportFilter.Period, false),
        new("supplier-quality", "Supplier quality", "Nonconformances attributed to suppliers with open, severity, and quantity totals over a date range.", ReportFilter.Period, false, SupplierFilter: true),
        new("ap-aging", "AP aging", "Open supplier invoice amounts and overdue days by aging bucket as of a date.", ReportFilter.AsOf, false),
        new("group-summary", "Group summary", "Inventory value and open document counts per legal entity.", ReportFilter.None, false),
        new("group-financials", "Group financial summary", "Inventory value, WIP, receivables, payables, and revenue converted to group currency per legal entity with a group total.", ReportFilter.AsOf, false),
        new("intercompany", "Intercompany eliminations", "Open receivable and payable balances per legal-entity pair converted to group currency with a symmetric elimination and linked order counts; ledgers stay untouched.", ReportFilter.AsOf, false),
        new("lot-genealogy", "Lot genealogy", "Parent and child lots traced through production and goods flows.", ReportFilter.Lot, true),
        new("financial-statements", "Financial statements", "Trial balance, income statement, balance sheet, or cash flow derived from posted entries.", ReportFilter.Period, true, Statement: true),
    ];


}
