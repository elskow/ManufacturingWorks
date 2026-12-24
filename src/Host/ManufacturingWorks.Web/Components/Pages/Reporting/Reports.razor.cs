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

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _resultProblem;
    private readonly Dictionary<string, string> _fieldErrors = [];

    private List<LegalEntity> _entities = [];
    private string _reportKey = "inventory-balances";
    private string _renderedReportKey = "inventory-balances";
    private string _entitySelection = "";
    private string _from = YearStart();
    private string _to = Today();
    private string _asOf = Today();
    private string _lotId = "";
    private string _statement = "trial-balance";

    private List<LotOption> _lotOptions = [];
    private bool _lotsLoading;

    private string _warehouseId = "";
    private string _itemId = "";
    private string _supplierId = "";
    private List<FilterOption> _warehouseOptions = [];
    private List<FilterOption> _itemOptions = [];
    private List<FilterOption> _supplierOptions = [];
    private bool _filtersLoading;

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

    private ReportDefinition SelectedReport =>
        ReportDefinitions.First(x => x.Key == _reportKey);

    private Guid? SelectedEntityId =>
        Guid.TryParse(_entitySelection, out var id) ? id : null;

    private bool AllEntitiesSelected => _entitySelection == "all";

    private string? CurrentTimezone =>
        SelectedEntityId is { } id ? _entities.FirstOrDefault(entity => entity.Id == id)?.TimeZone : null;

    private string? CurrentCurrency =>
        SelectedEntityId is { } id ? _entities.FirstOrDefault(entity => entity.Id == id)?.BaseCurrency : null;

    private bool IsGroupReport => SelectedReport.Key is "group-summary" or "group-financials" or "intercompany";

    private static bool IsGroupKey(string key) => key is "group-summary" or "group-financials" or "intercompany";

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            _loading = false;
            return;
        }

        _entities = entities.Value;
        var resolved = await Scope.ResolveAsync(_entities);
        _entitySelection = resolved?.ToString() ?? "";

        if (resolved is { } entityId)
        {
            Scope.Remember(entityId);
        }

        if (!string.IsNullOrEmpty(_entitySelection))
        {
            await LoadFilterOptionsAsync();
            await RunReportAsync();
        }

        _loading = false;
    }

    private async Task OnReportChangedAsync()
    {
        _fieldErrors.Clear();
        _resultProblem = null;
        _warehouseId = "";
        _itemId = "";
        _supplierId = "";

        if (IsGroupReport && !IsGroupKey(_renderedReportKey) && !AllEntitiesSelected)
        {
            _entitySelection = "all";
        }
        else if (SelectedReport.SingleEntity && AllEntitiesSelected)
        {
            var first = (Scope.LegalEntityId is { } remembered ? _entities.FirstOrDefault(entity => entity.Id == remembered) : null)
                ?? _entities.FirstOrDefault(entity => entity.Status == "active")
                ?? _entities.FirstOrDefault();
            _entitySelection = first?.Id.ToString() ?? "";
            if (first is not null)
            {
                Scope.Remember(first.Id);
            }
        }

        _renderedReportKey = _reportKey;

        if (SelectedReport.Filter == ReportFilter.Lot)
        {
            ResetResult();
            await LoadLotsAsync();
            return;
        }

        if (string.IsNullOrEmpty(_entitySelection))
        {
            ResetResult();
            return;
        }

        await LoadFilterOptionsAsync();
        await RunReportAsync();
    }

    private async Task OnEntityChangedAsync()
    {
        _fieldErrors.Clear();
        _resultProblem = null;
        _warehouseId = "";
        _itemId = "";
        _supplierId = "";

        if (SelectedEntityId is { } entityId)
        {
            Scope.Remember(entityId);
        }

        if (SelectedReport.Filter == ReportFilter.Lot)
        {
            _lotId = "";
            ResetResult();
            await LoadLotsAsync();
            return;
        }

        await LoadFilterOptionsAsync();
        await RunReportAsync();
    }

    private async Task LoadFilterOptionsAsync()
    {
        _warehouseOptions = [];
        _itemOptions = [];
        _supplierOptions = [];
        var report = SelectedReport;

        if (!report.WarehouseFilter && !report.ItemFilter && !report.SupplierFilter)
        {
            return;
        }

        _filtersLoading = true;

        try
        {
            if (report.WarehouseFilter && SelectedEntityId is { } warehouseEntityId)
            {
                var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={warehouseEntityId}");

                if (warehouses.Ok && warehouses.Value is not null)
                {
                    _warehouseOptions = warehouses.Value
                        .OrderBy(warehouse => warehouse.Code, StringComparer.Ordinal)
                        .Select(warehouse => new FilterOption(warehouse.Id, $"{warehouse.Code} · {warehouse.Name}"))
                        .ToList();
                }
            }

            if (report.ItemFilter && SelectedEntityId is { } itemEntityId)
            {
                var items = await Api.GetAllAsync<Item>($"items?legalEntityId={itemEntityId}");

                if (items.Ok && items.Value is not null)
                {
                    _itemOptions = items.Value
                        .OrderBy(item => item.Code, StringComparer.Ordinal)
                        .Select(item => new FilterOption(item.Id, $"{item.Code} · {item.Name}"))
                        .ToList();
                }
            }

            if (report.SupplierFilter)
            {
                var entityIds = SelectedEntityId is { } supplierEntityId
                    ? new List<Guid> { supplierEntityId }
                    : AllEntitiesSelected
                        ? _entities.Where(entity => entity.Status == "active").Select(entity => entity.Id).ToList()
                        : [];
                var partners = new Dictionary<Guid, BusinessPartner>();

                foreach (var entityId in entityIds)
                {
                    var response = await Api.GetAllAsync<BusinessPartner>(
                        $"business-partners?legalEntityId={entityId}&supplier=true");

                    if (response.Ok && response.Value is not null)
                    {
                        foreach (var partner in response.Value)
                        {
                            partners[partner.Id] = partner;
                        }
                    }
                }

                _supplierOptions = partners.Values
                    .OrderBy(partner => partner.Code, StringComparer.Ordinal)
                    .Select(partner => new FilterOption(partner.Id, $"{partner.Code} · {partner.Name}"))
                    .ToList();
            }
        }
        finally
        {
            _filtersLoading = false;
        }

        if (_warehouseId.Length > 0 && !_warehouseOptions.Any(option => option.Id.ToString() == _warehouseId))
        {
            _warehouseId = "";
        }

        if (_itemId.Length > 0 && !_itemOptions.Any(option => option.Id.ToString() == _itemId))
        {
            _itemId = "";
        }

        if (_supplierId.Length > 0 && !_supplierOptions.Any(option => option.Id.ToString() == _supplierId))
        {
            _supplierId = "";
        }
    }

    private async Task OnStatementChangedAsync()
    {
        _fieldErrors.Clear();
        _resultProblem = null;
        await RunReportAsync();
    }

    private async Task OnFromChangedAsync(ChangeEventArgs args)
    {
        _from = args.Value?.ToString() ?? string.Empty;
        await RunFilterChangedAsync();
    }

    private async Task OnToChangedAsync(ChangeEventArgs args)
    {
        _to = args.Value?.ToString() ?? string.Empty;
        await RunFilterChangedAsync();
    }

    private async Task OnAsOfChangedAsync(ChangeEventArgs args)
    {
        _asOf = args.Value?.ToString() ?? string.Empty;
        await RunFilterChangedAsync();
    }

    private async Task OnLotChangedAsync()
    {
        await RunFilterChangedAsync();
    }

    private async Task RunFilterChangedAsync()
    {
        _fieldErrors.Clear();
        _resultProblem = null;
        await RunReportAsync();
    }

    private async Task LoadLotsAsync()
    {
        _lotOptions = [];

        if (SelectedEntityId is not { } entityId)
        {
            return;
        }

        _lotsLoading = true;
        var balances = await Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={entityId}");
        var lots = await Api.GetAllAsync<LotView>("lots");
        var items = await Api.GetAllAsync<Item>($"items?legalEntityId={entityId}");
        _lotsLoading = false;

        if (!balances.Ok || balances.Value is null || !lots.Ok || lots.Value is null || !items.Ok || items.Value is null)
        {
            return;
        }

        var lotById = lots.Value.ToDictionary(lot => lot.Id);
        var itemById = items.Value.ToDictionary(item => item.Id);
        var itemByLot = balances.Value
            .Where(balance => balance.LotId is not null)
            .GroupBy(balance => balance.LotId!.Value)
            .ToDictionary(group => group.Key, group => group.First().ItemId);

        _lotOptions = itemByLot
            .Select(pair =>
            {
                var lot = lotById.GetValueOrDefault(pair.Key);
                var item = itemById.GetValueOrDefault(lot?.ItemId ?? pair.Value);
                var code = lot?.Code ?? pair.Key.ToString()[..8];
                var itemLabel = item is null ? "" : $" · {item.Code} {item.Name}";
                return new LotOption(pair.Key, $"{code}{itemLabel}");
            })
            .OrderBy(option => option.Label, StringComparer.Ordinal)
            .ToList();

        if (_lotId.Length > 0 && !_lotOptions.Any(option => option.Id.ToString() == _lotId))
        {
            _lotId = "";
        }
    }

    private async Task RunReportAsync()
    {
        _fieldErrors.Clear();
        _resultProblem = null;

        var report = SelectedReport;
        var query = new List<string>();
        var effectiveFrom = _from.Trim();
        var effectiveTo = _to.Trim();
        var effectiveAsOf = _asOf.Trim();

        if (!report.SingleEntity && AllEntitiesSelected)
        {
            var activeIds = _entities
                .Where(entity => entity.Status == "active")
                .Select(entity => entity.Id)
                .ToList();

            if (activeIds.Count == 0)
            {
                AddFieldError("legalEntityId", UiText.T("No active legal entities are authorized for this session."));
                ResetResult();
                return;
            }

            query.Add($"legalEntityIds={string.Join(",", activeIds)}");
        }
        else
        {
            if (SelectedEntityId is not { } entityId)
            {
                AddFieldError("legalEntityId", UiText.T("Choose a legal entity."));
                ResetResult();
                return;
            }

            query.Add(report.SingleEntity
                ? $"legalEntityId={entityId}"
                : $"legalEntityIds={entityId}");
        }

        switch (report.Filter)
        {
            case ReportFilter.Period:
                if (!TryDate(effectiveFrom, out var fromDate) || !TryDate(effectiveTo, out var toDate))
                {
                    AddFieldError("from", UiText.T("Enter a start date."));
                    AddFieldError("to", UiText.T("Enter an end date."));
                    ResetResult();
                    return;
                }

                if (fromDate > toDate)
                {
                    AddFieldError("from", UiText.T("The start date must be on or before the end date."));
                    ResetResult();
                    return;
                }

                effectiveFrom = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                effectiveTo = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                query.Add($"from={effectiveFrom}");
                query.Add($"to={effectiveTo}");
                break;
            case ReportFilter.AsOf:
                if (!TryDate(effectiveAsOf, out var asOfDate))
                {
                    AddFieldError("asOf", UiText.T("Enter an as-of date."));
                    ResetResult();
                    return;
                }

                effectiveAsOf = asOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                query.Add($"asOf={effectiveAsOf}");
                break;
            case ReportFilter.Lot:
                if (!Guid.TryParse(_lotId, out var lotId) || lotId == Guid.Empty)
                {
                    AddFieldError("lotId", _lotsLoading ? UiText.T("Lots are still loading.") : _lotOptions.Count == 0 ? UiText.T("No lot-tracked stock exists for this legal entity.") : UiText.T("Choose a lot."));
                    ResetResult();
                    return;
                }

                query.Add($"lotId={lotId}");
                break;
        }

        if (report.WarehouseFilter && Guid.TryParse(_warehouseId, out var warehouseId) && warehouseId != Guid.Empty)
        {
            query.Add($"warehouseId={warehouseId}");
        }

        if (report.ItemFilter && Guid.TryParse(_itemId, out var itemId) && itemId != Guid.Empty)
        {
            query.Add($"itemId={itemId}");
        }

        if (report.SupplierFilter && Guid.TryParse(_supplierId, out var supplierId) && supplierId != Guid.Empty)
        {
            query.Add($"supplierId={supplierId}");
        }

        var path = report.Statement
            ? $"reports/financial-statements/{_statement}?{string.Join("&", query)}"
            : $"reports/{report.Key}?{string.Join("&", query)}";

        _busy = true;

        if (report.Key == "lot-genealogy")
        {
            var result = await Api.GetAsync<LotGenealogyResult>(path);
            _busy = false;

            if (!result.Ok || result.Value is null)
            {
                ResetResult();
                _resultProblem = result.Problem;
                return;
            }

            _genealogy = result.Value;
            _envelope = result.Value.Envelope;
            _rows = [];
            _columns = [];
            _resultHeading = UiText.T("Lot genealogy");
            _resultStatement = "";
            _runScope = UiText.T("Lot {0}", result.Value.Lot.Code);
            _runAt = DateTimeOffset.UtcNow;
            _sortColumn = "";
            _page = 1;
            _expandedVarianceOrder = null;
            BuildGenealogyVisuals(result.Value);
            return;
        }

        var response = await Api.GetAsync<ReportResult>(path);
        _busy = false;

        if (!response.Ok || response.Value is null)
        {
            ResetResult();
            _resultProblem = response.Problem;
            return;
        }

        _genealogy = null;
        _envelope = response.Value.Envelope;
        _totalsByStatus = response.Value.TotalsByStatus;
        _totalValue = response.Value.TotalValue;
        _buckets = response.Value.Buckets;
        _reconciliation = response.Value.Reconciliation;
        _sections = response.Value.Sections;
        _totalDebit = response.Value.TotalDebit;
        _totalCredit = response.Value.TotalCredit;
        _netAmount = response.Value.NetAmount;
        _groupTotal = response.Value.Total;
        _consolidation = response.Value.Consolidation;
        _eliminations = response.Value.Eliminations;
        _kpi = response.Value.Kpi;
        _scrapKpi = response.Value.ScrapKpi;
        _openOrders = response.Value.OpenOrders;
        _yieldPercent = response.Value.YieldPercent;
        _resultStatement = report.Statement ? _statement : "";
        _resultHeading = report.Statement
            ? UiText.T("{0} · {1}", UiText.T(report.Title), StatementLabel(_statement))
            : UiText.T(report.Title);
        _runScope = report.Filter switch
        {
            ReportFilter.Period => UiText.T("Period {0} → {1}", effectiveFrom, effectiveTo),
            ReportFilter.AsOf => UiText.T("As of {0}", effectiveAsOf),
            _ => UiText.T("As of {0}", response.Value.Envelope.AsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        };

        if (_consolidation == false && !string.IsNullOrWhiteSpace(_eliminations))
        {
            _runScope += _eliminations == "none"
                ? UiText.T(" · Not consolidated · no eliminations")
                : UiText.T(" · Not consolidated · eliminations {0}", _eliminations);
        }

        if (report.Key == "production-variance")
        {
            _runScope += UiText.T(" · Residual WIP posts to the variance account on close");
        }

        if (_kpi is { } kpiDefinition)
        {
            _runScope += UiText.T(" · KPI {0} v{1}", kpiDefinition.Code, kpiDefinition.Version);
        }

        if (SelectedReport.WarehouseFilter && _warehouseOptions.FirstOrDefault(option => option.Id.ToString() == _warehouseId) is { } warehouseFilter)
        {
            _runScope += UiText.T(" · Warehouse {0}", warehouseFilter.Label);
        }

        if (SelectedReport.ItemFilter && _itemOptions.FirstOrDefault(option => option.Id.ToString() == _itemId) is { } itemFilter)
        {
            _runScope += UiText.T(" · Item {0}", itemFilter.Label);
        }

        if (SelectedReport.SupplierFilter && _supplierOptions.FirstOrDefault(option => option.Id.ToString() == _supplierId) is { } supplierFilter)
        {
            _runScope += UiText.T(" · Supplier {0}", supplierFilter.Label);
        }

        _runAt = DateTimeOffset.UtcNow;

        var element = report.Statement ? response.Value.Lines : response.Value.Rows;

        _rows = element is { } rows && rows.ValueKind == JsonValueKind.Array
            ? rows.EnumerateArray().ToList()
            : [];
        _columns = ColumnsFor(report.Key);
        _sortColumn = "";
        _sortDescending = false;
        _page = 1;
        _expandedVarianceOrder = null;

        BuildVisuals();
    }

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
