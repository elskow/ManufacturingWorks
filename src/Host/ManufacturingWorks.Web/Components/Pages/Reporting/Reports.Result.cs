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
    private static readonly ReportColumn[] LotColumns =
    [
        new("Depth", "depth"),
        new("Lot", "lotCode"),
        new("Item", "itemCode"),
        new("Quantity", "quantity"),
        new("Source", "sourceType"),
        new("Created", "createdAt"),
    ];

    private const int PageSize = 25;

    private ReportEnvelope? _envelope;
    private List<JsonElement> _rows = [];
    private List<ReportColumn> _columns = [];
    private LotGenealogyResult? _genealogy;

    private JsonElement? _totalsByStatus;
    private JsonElement? _totalValue;
    private JsonElement? _buckets;
    private JsonElement? _reconciliation;
    private JsonElement? _sections;
    private JsonElement? _totalDebit;
    private JsonElement? _totalCredit;
    private JsonElement? _netAmount;
    private JsonElement? _groupTotal;
    private bool? _consolidation;
    private string? _eliminations;
    private KpiDefinition? _kpi;
    private KpiDefinition? _scrapKpi;
    private int? _openOrders;
    private decimal? _yieldPercent;

    private string _resultHeading = "";
    private string _resultStatement = "";
    private string _runScope = "";
    private DateTimeOffset? _runAt;

    private IReadOnlyList<ReportMetric> _metrics = [];
    private ReportColumnChartData? _columnChart;
    private ReportPairedChartData? _pairedChart;
    private ReportSegmentChartData? _segmentChart;
    private IReadOnlyList<RankedBars.Item> _rankedItems = [];
    private string? _rankedCaption;
    private Func<decimal, string>? _rankedFormat;
    private bool _rankedToneBySign;

    private string _sortColumn = "";
    private bool _sortDescending;
    private int _page = 1;
    private string? _expandedVarianceOrder;

    private void ResetResult()
    {
        _envelope = null;
        _rows = [];
        _columns = [];
        _genealogy = null;
        _totalsByStatus = null;
        _totalValue = null;
        _buckets = null;
        _reconciliation = null;
        _sections = null;
        _totalDebit = null;
        _totalCredit = null;
        _netAmount = null;
        _groupTotal = null;
        _consolidation = null;
        _eliminations = null;
        _kpi = null;
        _scrapKpi = null;
        _openOrders = null;
        _yieldPercent = null;
        _resultHeading = "";
        _resultStatement = "";
        _runScope = "";
        _runAt = null;
        _sortColumn = "";
        _sortDescending = false;
        _page = 1;
        _expandedVarianceOrder = null;
        ResetVisuals();
    }

    private int ChartCount =>
        (_columnChart is null ? 0 : 1)
        + (_pairedChart is null ? 0 : 1)
        + (_segmentChart is null ? 0 : 1)
        + (_rankedItems.Count > 0 ? 1 : 0);

    private void ResetVisuals()
    {
        _metrics = [];
        _columnChart = null;
        _pairedChart = null;
        _segmentChart = null;
        _rankedItems = [];
        _rankedCaption = null;
        _rankedFormat = null;
        _rankedToneBySign = false;
    }

    private static List<ReportColumn> ColumnsFor(string key) => key switch
    {
        "inventory-balances" =>
        [
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Warehouse", "warehouseCode"),
            new("Location", "storageLocationCode"),
            new("Lot", "lotCode"),
            new("Status", "stockStatus"),
            new("On hand", "onHand"),
            new("Reserved", "reserved"),
            new("Quality hold", "qualityHold"),
            new("Blocked", "blocked"),
            new("In transit", "inTransit"),
            new("Scrap", "scrap"),
            new("Unit cost", "unitCost"),
            new("Value", "value"),
        ],
        "inventory-movements" =>
        [
            new("Occurred", "occurredAt"),
            new("Posted", "postedAt"),
            new("Movement", "movementType"),
            new("Direction", "direction"),
            new("Item", "itemCode"),
            new("Warehouse", "warehouseCode"),
            new("Location", "storageLocationCode"),
            new("Lot", "lotCode"),
            new("Quantity", "quantity"),
            new("Running balance", "runningBalance"),
            new("Document", "documentRef.documentNumber"),
        ],
        "stock-aging" =>
        [
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Category", "itemCategoryId"),
            new("Warehouse", "warehouseCode"),
            new("Lot", "lotCode"),
            new("Status", "stockStatus"),
            new("Quantity", "quantity"),
            new("Value", "value"),
            new("Last receipt", "lastReceiptDate"),
            new("Days", "daysSinceReceipt"),
            new("Bucket", "bucket"),
        ],
        "stock-card" =>
        [
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Warehouse", "warehouseCode"),
            new("Location", "storageLocationCode"),
            new("Lot", "lotCode"),
            new("Status", "stockStatus"),
            new("Opening qty", "openingQuantity"),
            new("Opening value", "openingValue"),
            new("In qty", "inQuantity"),
            new("In value", "inValue"),
            new("Out qty", "outQuantity"),
            new("Out value", "outValue"),
            new("Closing qty", "closingQuantity"),
            new("Closing value", "closingValue"),
            new("Documents", "documentCount"),
        ],
        "expiring-lots" =>
        [
            new("Lot", "lotCode"),
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Warehouse", "warehouseCode"),
            new("Location", "storageLocationCode"),
            new("Status", "stockStatus"),
            new("Quantity", "quantity"),
            new("Value", "value"),
            new("Expires", "expiresAt"),
            new("Days to expiry", "daysToExpiry"),
            new("Expired", "expired"),
        ],
        "below-minimum" =>
        [
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Unit", "uom"),
            new("On hand", "onHandQuantity"),
            new("Safety stock", "safetyStockQuantity"),
            new("Shortfall", "shortfallQuantity"),
            new("Shortfall %", "shortfallPercentage"),
        ],
        "dead-stock" =>
        [
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Warehouse", "warehouseCode"),
            new("Location", "storageLocationCode"),
            new("Lot", "lotCode"),
            new("Status", "stockStatus"),
            new("Quantity", "quantity"),
            new("Value", "value"),
            new("Last movement", "lastMovementAt"),
            new("Days idle", "daysSinceLastMovement"),
        ],
        "count-variance" =>
        [
            new("Count", "countNumber"),
            new("Warehouse", "warehouseCode"),
            new("Location", "storageLocationCode"),
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Lot", "lotCode"),
            new("Serial", "serialCode"),
            new("Status", "stockStatus"),
            new("Projected", "projectedQuantity"),
            new("Counted", "countedQuantity"),
            new("Difference", "differenceQuantity"),
            new("Counted at", "countedAt"),
            new("Posted", "postedAt"),
        ],
        "procurement-spend" =>
        [
            new("Supplier", "supplierCode"),
            new("Name", "supplierName"),
            new("Ordered", "orderedValue"),
            new("Received", "receivedValue"),
        ],
        "supplier-performance" =>
        [
            new("Supplier", "supplierCode"),
            new("Name", "supplierName"),
            new("Receipts", "receiptCount"),
            new("On time", "onTimeCount"),
            new("On-time %", "onTimePercentage"),
            new("Avg days late", "averageDaysLate"),
            new("Reason", "reason"),
        ],
        "open-purchase-orders" =>
        [
            new("Order", "documentNumber"),
            new("Supplier", "supplierCode"),
            new("Supplier name", "supplierName"),
            new("Item", "itemCode"),
            new("Item name", "itemName"),
            new("Ordered", "orderedQuantity"),
            new("Received", "receivedQuantity"),
            new("Invoiced", "invoicedQuantity"),
            new("Column.OpenQuantity", "openQuantity"),
            new("Unit price", "unitPrice"),
            new("Open value", "openValue"),
            new("Promised", "promisedDate"),
            new("Days overdue", "daysOverdue"),
            new("Status", "deliveryState"),
        ],
        "sales-fulfillment" =>
        [
            new("Order", "salesOrderNumber"),
            new("Line", "lineNumber"),
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Status", "status"),
            new("Ordered", "ordered"),
            new("Reserved", "reserved"),
            new("Delivered", "delivered"),
            new("Invoiced", "invoiced"),
            new("Lead time", "leadTimeDays"),
        ],
        "sales-margin" =>
        [
            new("Order", "orderNumber"),
            new("Delivery", "deliveryNumber"),
            new("Customer", "customerCode"),
            new("Customer name", "customerName"),
            new("Item", "itemCode"),
            new("Item name", "itemName"),
            new("Column.DeliveredOn", "deliveryDate"),
            new("Quantity", "quantity"),
            new("Revenue", "revenue"),
            new("Cost", "cost"),
            new("Margin", "margin"),
            new("Margin %", "marginPercentage"),
        ],
        "outstanding-invoices" =>
        [
            new("Invoice", "documentNumber"),
            new("Customer", "customerCode"),
            new("Name", "customerName"),
            new("Invoice date", "invoiceDate"),
            new("Due date", "dueDate"),
            new("Days overdue", "daysOverdue"),
            new("Gross", "grossAmount"),
            new("Column.OpenAmount", "openAmount"),
        ],
        "production-output" =>
        [
            new("Order", "orderNumber"),
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Lot", "lotCode"),
            new("Serial", "serialCode"),
            new("Status", "status"),
            new("Planned", "plannedQuantity"),
            new("Actual", "actualQuantity"),
            new("Scrap", "scrapQuantity"),
            new("Yield %", "yieldPercentage"),
            new("Planned finish", "plannedFinish"),
        ],
        "production-variance" =>
        [
            new("Order", "orderNumber"),
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Status", "status"),
            new("Planned material", "plannedMaterialQuantity"),
            new("Consumed", "consumedMaterialQuantity"),
            new("Material variance", "materialVariance"),
            new("Planned output", "plannedOutputQuantity"),
            new("Reported output", "reportedOutputQuantity"),
            new("Output variance", "outputVariance"),
            new("Scrap", "scrapQuantity"),
            new("WIP value", "wipValue"),
            new("Output value", "outputValue"),
            new("Variance value", "varianceValue"),
        ],
        "production-scrap" =>
        [
            new("Order", "orderNumber"),
            new("Operation", "operationSequence"),
            new("Item", "itemCode"),
            new("Item name", "itemName"),
            new("Kind", "kind"),
            new("Reason", "reasonCode"),
            new("Quantity", "quantity"),
            new("Rate %", "ratePercentage"),
            new("Records", "recordCount"),
            new("Last recorded", "lastRecordedAt"),
        ],
        "quality-metrics" =>
        [
            new("Item", "itemCode"),
            new("Name", "itemName"),
            new("Unit", "uom"),
            new("Inspections", "inspectionCount"),
            new("Passed", "passedInspectionCount"),
            new("Failed", "failedInspectionCount"),
            new("Open inspections", "openInspectionCount"),
            new("Pass rate %", "passRatePercentage"),
            new("NCRs", "nonconformanceCount"),
            new("Open NCRs", "openNonconformanceCount"),
            new("Affected qty", "affectedQuantity"),
            new("Remaining qty", "remainingQuantity"),
            new("CAPAs", "correctiveActionCount"),
            new("Open CAPAs", "openCorrectiveActionCount"),
            new("Overdue CAPAs", "overdueCorrectiveActionCount"),
        ],
        "quality-reason-pareto" =>
        [
            new("Reason", "reasonCode"),
            new("Description", "description"),
            new("Unit", "uom"),
            new("NCRs", "nonconformanceCount"),
            new("Column.OpenCount", "openNonconformanceCount"),
            new("Items", "itemCount"),
            new("Affected qty", "affectedQuantity"),
            new("Remaining qty", "remainingQuantity"),
            new("Share %", "sharePercentage"),
        ],
        "quality-disposition-outcomes" =>
        [
            new("Decision", "decision"),
            new("Target status", "targetStatus"),
            new("Unit", "uom"),
            new("Dispositions", "dispositionCount"),
            new("NCRs", "nonconformanceCount"),
            new("Quantity", "quantity"),
        ],
        "supplier-quality" =>
        [
            new("Supplier", "supplierCode"),
            new("Supplier name", "supplierName"),
            new("Item", "itemCode"),
            new("Item name", "itemName"),
            new("Unit", "uom"),
            new("NCRs", "nonconformanceCount"),
            new("Column.OpenCount", "openNonconformanceCount"),
            new("Critical", "criticalCount"),
            new("Major", "majorCount"),
            new("Minor", "minorCount"),
            new("Affected qty", "affectedQuantity"),
            new("Remaining qty", "remainingQuantity"),
        ],
        "ap-aging" =>
        [
            new("Supplier", "supplierCode"),
            new("Supplier name", "supplierName"),
            new("Document", "documentNumber"),
            new("Supplier invoice", "supplierInvoiceNumber"),
            new("Invoice date", "invoiceDate"),
            new("Due date", "dueDate"),
            new("Days overdue", "daysOverdue"),
            new("Status", "status"),
            new("Gross", "grossAmount"),
            new("Column.OpenAmount", "openAmount"),
        ],
        "capa-aging" =>
        [
            new("Action", "actionNumber"),
            new("Owner", "ownerId"),
            new("Status", "status"),
            new("Due date", "dueDate"),
            new("Created", "createdAt"),
            new("Age days", "ageDays"),
            new("Overdue", "overdue"),
            new("Days overdue", "daysOverdue"),
            new("Linked NCRs", "nonconformanceCount"),
            new("NCR numbers", "nonconformanceNumbers"),
        ],
        "group-summary" =>
        [
            new("Legal entity", "legalEntityCode"),
            new("Name", "legalEntityName"),
            new("Active items", "activeItemCount"),
            new("Open PO", "openPurchaseOrderCount"),
            new("Open SO", "openSalesOrderCount"),
            new("Production in progress", "productionOrdersInProgress"),
            new("Inventory value", "inventoryValue"),
        ],
        "group-financials" =>
        [
            new("Legal entity", "legalEntityCode"),
            new("Name", "legalEntityName"),
            new("Inventory value", "inventoryValue"),
            new("Work in progress", "workInProgress"),
            new("Accounts receivable", "accountsReceivable"),
            new("Accounts payable", "accountsPayable"),
            new("Revenue", "revenue"),
        ],
        "intercompany" =>
        [
            new("Seller", "sellerLegalEntityCode"),
            new("Buyer", "buyerLegalEntityCode"),
            new("Currency", "currency"),
            new("Intercompany sales", "intercompanySales"),
            new("Intercompany purchases", "intercompanyPurchases"),
            new("Open receivable", "openReceivable"),
            new("Open payable", "openPayable"),
            new("Elimination", "receivablePayableElimination"),
            new("Unmatched receivable", "unmatchedReceivable"),
            new("Unmatched payable", "unmatchedPayable"),
            new("Linked sales orders", "linkedSalesOrderCount"),
            new("Linked purchase orders", "linkedPurchaseOrderCount"),
        ],
        "financial-statements" =>
        [
            new("Account", "accountCode"),
            new("Name", "accountName"),
            new("Type", "accountType"),
            new("Normal balance", "normalBalance"),
            new("Debit", "debit"),
            new("Credit", "credit"),
            new("Amount", "amount"),
            new("Excluded", "excluded"),
            new("Exclusion reason", "exclusionReason"),
        ],
        _ =>
        [
            new("Value", ""),
        ],
    };

    private void BuildVisuals()
    {
        ResetVisuals();

        switch (SelectedReport.Key)
        {
            case "inventory-balances":
                BuildInventoryBalancesVisuals();
                break;
            case "inventory-movements":
                BuildInventoryMovementsVisuals();
                break;
            case "stock-aging":
                BuildStockAgingVisuals();
                break;
            case "procurement-spend":
                BuildProcurementSpendVisuals();
                break;
            case "supplier-performance":
                BuildSupplierPerformanceVisuals();
                break;
            case "open-purchase-orders":
                BuildOpenPurchaseOrdersVisuals();
                break;
            case "sales-fulfillment":
                BuildSalesFulfillmentVisuals();
                break;
            case "sales-margin":
                BuildSalesMarginVisuals();
                break;
            case "outstanding-invoices":
                BuildOutstandingInvoicesVisuals();
                break;
            case "production-output":
                BuildProductionOutputVisuals();
                break;
            case "production-variance":
                BuildProductionVarianceVisuals();
                break;
            case "production-scrap":
                BuildProductionScrapVisuals();
                break;
            case "quality-metrics":
                BuildQualityMetricsVisuals();
                break;
            case "group-summary":
                BuildGroupSummaryVisuals();
                break;
            case "group-financials":
                BuildGroupFinancialVisuals();
                break;
            case "financial-statements":
                BuildFinancialStatementVisuals();
                break;
        }
    }
}
