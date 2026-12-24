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

    private void BuildGenealogyVisuals(LotGenealogyResult genealogy)
    {
        ResetVisuals();
        _metrics =
        [
            new(UiText.T("Parent lots"), genealogy.Parents.Count.ToString(CultureInfo.InvariantCulture), genealogy.Parents.Count == 1 ? UiText.T("1 lot") : UiText.T("{0} lots", genealogy.Parents.Count)),
            new(UiText.T("Child lots"), genealogy.Children.Count.ToString(CultureInfo.InvariantCulture), genealogy.Children.Count == 1 ? UiText.T("1 lot") : UiText.T("{0} lots", genealogy.Children.Count)),
            new(UiText.T("Max depth"), genealogy.MaxDepthReached.ToString(CultureInfo.InvariantCulture), UiText.T("Depth limit {0}", genealogy.MaxDepthLimit)),
            new(UiText.T("Cycle"), genealogy.CycleDetected ? UiText.T("Detected") : UiText.T("None"), genealogy.CycleDetected ? UiText.T("Loop in lot flow") : UiText.T("Acyclic trace"), genealogy.CycleDetected ? "error" : "success"),
            new(UiText.T("Trace"), genealogy.Truncated ? UiText.T("Truncated") : UiText.T("Complete"), genealogy.Truncated ? UiText.T("Depth or cycle limit reached") : UiText.T("Every branch resolved"), genealogy.Truncated ? "warn" : "success"),
        ];
    }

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

    private void BuildInventoryBalancesVisuals()
    {
        var totalCurrency = _envelope?.Currency;
        var totalValue = 0m;

        if (_totalValue is { } element && TryMoney(element, out var totalAmount, out var totalMoneyCurrency))
        {
            totalValue = totalAmount;
            if (!string.IsNullOrWhiteSpace(totalMoneyCurrency))
            {
                totalCurrency = totalMoneyCurrency;
            }
        }
        else
        {
            totalValue = _rows.Sum(row => TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m);
        }

        var statusGroups = ArrayOf(_totalsByStatus)
            .Select(status =>
            {
                var name = TextValue(status, "status");
                var count = TryGet(status, "rowCount", out var countElement) && TryNumber(countElement, out var countValue) ? (int)countValue : 0;
                var value = TryGet(status, "value", out var valueElement) && TryMoney(valueElement, out var amount, out _) ? amount : 0m;
                return (Name: name, Count: count, Value: value);
            })
            .ToList();

        if (statusGroups.Count == 0)
        {
            statusGroups = _rows
                .Select(row => new
                {
                    Name = TextValue(row, "stockStatus"),
                    Value = TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m,
                })
                .GroupBy(row => row.Name)
                .Select(group => (Name: group.Key, Count: group.Count(), Value: group.Sum(row => row.Value)))
                .ToList();
        }

        var available = statusGroups.FirstOrDefault(group => group.Name == "available");
        var nonAvailable = statusGroups.Where(group => group.Name != "available").ToList();
        var nonAvailableValue = nonAvailable.Sum(group => group.Value);
        var nonAvailableNames = string.Join(", ", nonAvailable.Select(group => Display.Label(group.Name)));
        var itemCount = _rows.Select(row => TextValue(row, "itemCode")).Where(code => code.Length > 0).Distinct().Count();
        var reconciled = false;
        var difference = 0m;
        var hasReconciliation = false;

        if (_reconciliation is { } reconciliationElement)
        {
            hasReconciliation = true;
            reconciled = TryGet(reconciliationElement, "reconciled", out var reconciledValue)
                && reconciledValue.ValueKind == JsonValueKind.True;

            if (TryGet(reconciliationElement, "difference", out var differenceElement)
                && TryMoney(differenceElement, out var differenceAmount, out _))
            {
                difference = differenceAmount;
            }
        }

        _metrics =
        [
            new(UiText.T("Inventory value"), FormatMoney(totalValue, totalCurrency), UiText.T("{0} stock keys", _rows.Count)),
            new(UiText.T("Available"), FormatMoney(available.Value, totalCurrency), UiText.T("{0} rows", available.Count)),
            new(UiText.T("Non-available"), FormatMoney(nonAvailableValue, totalCurrency), nonAvailableNames.Length > 0 ? nonAvailableNames : UiText.T("None"), nonAvailableValue > 0 ? "warn" : null),
            new(UiText.T("Tracked items"), itemCount.ToString(CultureInfo.InvariantCulture), UiText.T("Items with balance")),
            new(UiText.T("Reconciliation"), !hasReconciliation ? "—" : reconciled ? UiText.T("Reconciled") : FormatMoney(difference, totalCurrency), !hasReconciliation ? UiText.T("No control balance") : reconciled ? UiText.T("Matches Accounting control") : UiText.T("Differs from Accounting control"), !hasReconciliation ? null : reconciled ? "success" : "danger"),
        ];

        var availableRows = _rows
            .Where(row => TextValue(row, "stockStatus") == "available")
            .Select(row => new
            {
                Code = TextValue(row, "itemCode"),
                Name = TextValue(row, "itemName"),
                Value = TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m,
            })
            .Where(row => row.Code.Length > 0)
            .GroupBy(row => row.Code)
            .Select(group => new
            {
                group.First().Code,
                Name = group.First().Name,
                Value = group.Sum(row => row.Value),
            })
            .Where(group => group.Value != 0)
            .OrderByDescending(group => group.Value)
            .ToList();

        var top = availableRows.Take(8).ToList();

        if (top.Count > 0)
        {
            _rankedItems = top.Select(group => new RankedBars.Item($"{group.Code} · {group.Name}", group.Value)).ToList();
            _rankedCaption = availableRows.Count > 8
                ? UiText.T("Available stock value · top 8 of {0} items", availableRows.Count)
                : availableRows.Count == 1
                    ? UiText.T("Available stock value · {0} item", availableRows.Count)
                    : UiText.T("Available stock value · {0} items", availableRows.Count);
            _rankedFormat = value => FormatMoney(value, totalCurrency);
        }
    }

    private void BuildInventoryMovementsVisuals()
    {
        var valueTotal = _rows.Sum(row => TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? Math.Abs(amount) : 0m);
        var documents = _rows.Select(row => TextValue(row, "documentNumber")).Where(number => number.Length > 0).Distinct().Count();
        var items = _rows.Select(row => TextValue(row, "itemCode")).Where(code => code.Length > 0).Distinct().Count();

        _metrics =
        [
            new(UiText.T("Movements"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Posted stock movements")),
            new(UiText.T("Value moved"), FormatMoney(valueTotal, _envelope?.Currency), UiText.T("Absolute posting value")),
            new(UiText.T("Documents"), documents.ToString(CultureInfo.InvariantCulture), UiText.T("Source documents")),
            new(UiText.T("Items"), items.ToString(CultureInfo.InvariantCulture), UiText.T("Items moved")),
        ];

        var zone = ResolveZone(CurrentTimezone);
        var dates = new List<DateTime>();
        foreach (var row in _rows)
        {
            if ((TryGet(row, "occurredAt", out var occurred) || TryGet(row, "postedAt", out occurred))
                && occurred.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(occurred.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
            {
                dates.Add(TimeZoneInfo.ConvertTime(timestamp, zone).DateTime);
            }
        }

        if (dates.Count == 0)
        {
            return;
        }

        var first = DateOnly.FromDateTime(dates.Min());
        var last = DateOnly.FromDateTime(dates.Max());
        var span = last.DayNumber - first.DayNumber;

        List<ReportColumnPoint> points;
        string bucketLabel;

        if (span <= 31)
        {
            bucketLabel = UiText.T("day");
            points = dates
                .GroupBy(date => DateOnly.FromDateTime(date))
                .OrderBy(group => group.Key)
                .Select(group => new ReportColumnPoint(
                    group.Key.ToString("MM-dd", CultureInfo.InvariantCulture),
                    group.Count(),
                    group.Count().ToString(CultureInfo.InvariantCulture)))
                .ToList();
        }
        else if (span <= 180)
        {
            bucketLabel = UiText.T("week");
            points = dates
                .GroupBy(date =>
                {
                    var day = DateOnly.FromDateTime(date);
                    var offset = ((int)day.DayOfWeek + 6) % 7;
                    return day.AddDays(-offset);
                })
                .OrderBy(group => group.Key)
                .Select(group => new ReportColumnPoint(
                    group.Key.ToString("MM-dd", CultureInfo.InvariantCulture),
                    group.Count(),
                    group.Count().ToString(CultureInfo.InvariantCulture)))
                .ToList();
        }
        else
        {
            bucketLabel = UiText.T("month");
            points = dates
                .GroupBy(date => new DateOnly(date.Year, date.Month, 1))
                .OrderBy(group => group.Key)
                .Select(group => new ReportColumnPoint(
                    group.Key.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    group.Count(),
                    group.Count().ToString(CultureInfo.InvariantCulture)))
                .ToList();
        }

        _columnChart = new ReportColumnChartData(
            UiText.T("Movements over time"),
            UiText.T("Posted movements by {0} · {1} total", bucketLabel, _rows.Count),
            points);
    }

    private void BuildStockAgingVisuals()
    {
        var currency = _envelope?.Currency;
        var valuation = 0m;
        var control = 0m;
        var difference = 0m;
        var reconciled = false;
        var hasReconciliation = false;
        string? reconciliationDetail = null;

        if (_reconciliation is { } reconciliationElement && reconciliationElement.ValueKind == JsonValueKind.Object)
        {
            hasReconciliation = true;
            if (TryGet(reconciliationElement, "valuationTotal", out var valuationElement) && TryMoney(valuationElement, out var valuationAmount, out var valuationCurrency))
            {
                valuation = valuationAmount;
                currency = string.IsNullOrWhiteSpace(valuationCurrency) ? currency : valuationCurrency;
            }

            if (TryGet(reconciliationElement, "controlBalance", out var controlElement) && TryMoney(controlElement, out var controlAmount, out _))
            {
                control = controlAmount;
            }

            if (TryGet(reconciliationElement, "difference", out var differenceElement) && TryMoney(differenceElement, out var differenceAmount, out _))
            {
                difference = differenceAmount;
            }

            reconciled = TryGet(reconciliationElement, "reconciled", out var reconciledElement)
                && reconciledElement.ValueKind == JsonValueKind.True;
            reconciliationDetail = reconciled ? UiText.T("Valuation matches control") : UiText.T("Valuation does not match control");
        }

        var buckets = ArrayOf(_buckets)
            .Select(bucket => new
            {
                Key = TextValue(bucket, "bucket"),
                Value = TryGet(bucket, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m,
                Keys = TryGet(bucket, "stockKeyCount", out var keyCount) && TryNumber(keyCount, out var keyValue) ? (int)keyValue : 0,
            })
            .ToList();

        if (buckets.Count == 0)
        {
            buckets = _rows
                .Select(row => new
                {
                    Key = TextValue(row, "bucket"),
                    Value = TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m,
                    Keys = 1,
                })
                .GroupBy(row => row.Key)
                .Select(group => new { Key = group.Key, Value = group.Sum(row => row.Value), Keys = group.Sum(row => row.Keys) })
                .ToList();
        }

        if (hasReconciliation)
        {
            _metrics =
            [
                new(UiText.T("Valuation total"), FormatMoney(valuation, currency), UiText.T("Stock ledger valuation")),
                new(UiText.T("Control balance"), FormatMoney(control, currency), UiText.T("Accounting control account")),
                new(UiText.T("Difference"), reconciled ? UiText.T("Reconciled") : FormatMoney(difference, currency), reconciliationDetail ?? (reconciled ? UiText.T("Valuation matches control") : UiText.T("Valuation does not match control")), reconciled ? "success" : "danger"),
                new(UiText.T("Stock keys"), buckets.Sum(bucket => bucket.Keys).ToString(CultureInfo.InvariantCulture), UiText.T("Across aging buckets")),
            ];
        }
        else
        {
            _metrics =
            [
                new(UiText.T("Stock keys"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Aged stock keys")),
                new(UiText.T("Valuation total"), FormatMoney(buckets.Sum(bucket => bucket.Value), currency), UiText.T("Across aging buckets")),
            ];
        }

        if (buckets.Count > 0)
        {
            _rankedItems = buckets
                .Select(bucket => new RankedBars.Item(BucketLabel(bucket.Key), bucket.Value))
                .ToList();
            _rankedCaption = UiText.T("Value by aging bucket · {0} buckets", buckets.Count);
            _rankedFormat = value => FormatMoney(value, currency);
        }
    }

    private void BuildProcurementSpendVisuals()
    {
        var rows = _rows
            .Select(row =>
            {
                var code = TextValue(row, "supplierCode");
                var name = TextValue(row, "supplierName");
                var ordered = TryGet(row, "orderedValue", out var orderedElement) && TryMoney(orderedElement, out var orderedAmount, out var orderedCurrency)
                    ? (Amount: orderedAmount, Currency: orderedCurrency)
                    : (Amount: 0m, Currency: TextValue(row, "currency"));
                var received = TryGet(row, "receivedValue", out var receivedElement) && TryMoney(receivedElement, out var receivedAmount, out var receivedCurrency)
                    ? (Amount: receivedAmount, Currency: receivedCurrency)
                    : (Amount: 0m, Currency: TextValue(row, "currency"));
                return new
                {
                    Code = code,
                    Name = name,
                    Ordered = ordered.Amount,
                    Received = received.Amount,
                    Currency = !string.IsNullOrWhiteSpace(ordered.Currency) ? ordered.Currency : received.Currency,
                };
            })
            .Where(row => row.Code.Length > 0 || row.Name.Length > 0)
            .ToList();

        var currencies = rows.Select(row => row.Currency).Where(currency => !string.IsNullOrWhiteSpace(currency)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var currency = currencies.Count == 1 ? currencies[0] : currencies.Count == 0 ? _envelope?.Currency : null;

        if (currency is null)
        {
            _metrics =
            [
                new(UiText.T("Suppliers"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Suppliers with spend")),
                new(UiText.T("Ordered"), UiText.T("Multiple currencies"), UiText.T("Select one legal entity")),
                new(UiText.T("Received"), UiText.T("Multiple currencies"), UiText.T("Select one legal entity")),
            ];
            return;
        }

        var orderedTotal = rows.Sum(row => row.Ordered);
        var receivedTotal = rows.Sum(row => row.Received);
        var openCommitment = orderedTotal - receivedTotal;

        _metrics =
        [
            new(UiText.T("Ordered"), FormatMoney(orderedTotal, currency), rows.Count == 1 ? UiText.T("{0} supplier", rows.Count) : UiText.T("{0} suppliers", rows.Count)),
            new(UiText.T("Received"), FormatMoney(receivedTotal, currency), orderedTotal == 0 ? UiText.T("No orders") : UiText.T("{0} of ordered", FormatPercent(receivedTotal / orderedTotal * 100))),
            new(UiText.T("Open commitment"), FormatMoney(openCommitment, currency), openCommitment > 0 ? UiText.T("Ordered minus received") : UiText.T("Fully received")),
        ];

        var top = rows
            .OrderByDescending(row => row.Ordered)
            .ThenByDescending(row => row.Received)
            .Take(8)
            .ToList();

        if (top.Count > 0)
        {
            _pairedChart = new ReportPairedChartData(
                UiText.T("Ordered vs received value"),
                rows.Count > 8 ? UiText.T("Top 8 of {0} suppliers", rows.Count) : rows.Count == 1 ? UiText.T("{0} supplier", rows.Count) : UiText.T("{0} suppliers", rows.Count),
                UiText.T("Ordered"),
                UiText.T("Received"),
                top.Select(row =>
                {
                    var label = row.Name.Length > 0 ? $"{row.Code} · {row.Name}" : row.Code;
                    return new ReportPairedPoint(label, FormatMoney(row.Ordered, currency), row.Ordered, FormatMoney(row.Received, currency), row.Received);
                }).ToList());
        }
    }

    private void BuildSupplierPerformanceVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                Code = TextValue(row, "supplierCode"),
                Name = TextValue(row, "supplierName"),
                Receipts = IntValue(row, "receiptCount"),
                OnTime = IntValue(row, "onTimeCount"),
                OnTimePercentage = TryGet(row, "onTimePercentage", out var percent) && TryNumber(percent, out var percentValue) ? percentValue : (decimal?)null,
                AverageDaysLate = TryGet(row, "averageDaysLate", out var late) && TryNumber(late, out var lateValue) ? lateValue : (decimal?)null,
            })
            .Where(row => row.Code.Length > 0 || row.Name.Length > 0)
            .ToList();

        var receiptTotal = rows.Sum(row => row.Receipts);
        var onTimeTotal = rows.Sum(row => row.OnTime);
        var onTimePercent = receiptTotal > 0 ? 100m * onTimeTotal / receiptTotal : (decimal?)null;
        var lateRows = rows.Where(row => row.AverageDaysLate is not null).ToList();
        var lateWeight = lateRows.Sum(row => row.Receipts);
        var averageLate = lateWeight > 0
            ? lateRows.Sum(row => row.AverageDaysLate!.Value * row.Receipts) / lateWeight
            : (decimal?)null;

        _metrics =
        [
            new(UiText.T("Suppliers"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Suppliers in scope")),
            new(UiText.T("Receipts"), receiptTotal.ToString(CultureInfo.InvariantCulture), UiText.T("Posted goods receipts")),
            new(UiText.T("On-time"), onTimePercent is null ? "—" : FormatPercent(onTimePercent.Value), onTimePercent is null ? UiText.T("No receipts in period") : UiText.T("{0} of {1} receipts", onTimeTotal, receiptTotal)),
            new(UiText.T("Avg days late"), averageLate is null ? "—" : averageLate.Value.ToString("0.#", CultureInfo.InvariantCulture), UiText.T("Weighted by receipts")),
            new(UiText.T("KPI"), _kpi?.Code ?? "—", _kpi is null ? UiText.T("No KPI definition") : UiText.T("v{0} · {1}", _kpi.Version, _kpi.Formula)),
        ];

        var top = rows
            .Where(row => row.Receipts > 0)
            .OrderByDescending(row => row.Receipts)
            .Take(8)
            .ToList();

        if (top.Count > 0)
        {
            _pairedChart = new ReportPairedChartData(
                UiText.T("Receipt timeliness by supplier"),
                top.Count < rows.Count(row => row.Receipts > 0)
                    ? UiText.T("Top 8 of {0} suppliers", rows.Count(row => row.Receipts > 0))
                    : top.Count == 1 ? UiText.T("{0} supplier", top.Count) : UiText.T("{0} suppliers", top.Count),
                UiText.T("On time"),
                UiText.T("Late"),
                top.Select(row =>
                {
                    var label = row.Name.Length > 0 ? $"{row.Code} · {row.Name}" : row.Code;
                    var late = Math.Max(0, row.Receipts - row.OnTime);
                    return new ReportPairedPoint(
                        label,
                        $"{row.OnTime}",
                        row.OnTime,
                        $"{late}",
                        late);
                }).ToList(),
                "success",
                "warn");
        }
    }

    private void BuildSalesFulfillmentVisuals()
    {
        var ordered = AggregateQuantity("ordered");
        var delivered = AggregateQuantity("delivered");
        var invoiced = AggregateQuantity("invoiced");
        var leadTimes = _rows
            .Select(row => TryGet(row, "leadTimeDays", out var lead) && TryNumber(lead, out var leadValue) ? leadValue : (decimal?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToList();

        _metrics =
        [
            new(UiText.T("Ordered"), QuantityAggregateText(ordered), _rows.Count == 1 ? UiText.T("{0} order line", _rows.Count) : UiText.T("{0} order lines", _rows.Count)),
            new(UiText.T("Delivered"), QuantityAggregateText(delivered), ordered.Value > 0 && delivered.Value is not null ? UiText.T("{0} of ordered", FormatPercent((delivered.Value!.Value / ordered.Value.Value) * 100)) : UiText.T("Quantity delivered")),
            new(UiText.T("Invoiced"), QuantityAggregateText(invoiced), UiText.T("Quantity invoiced")),
            new(UiText.T("Avg lead time"), leadTimes.Count == 0 ? "—" : UiText.T("{0} days", leadTimes.Average().ToString("0.#", CultureInfo.InvariantCulture)), leadTimes.Count == 1 ? UiText.T("{0} line measured", leadTimes.Count) : UiText.T("{0} lines measured", leadTimes.Count)),
        ];

        var segments = _rows
            .Select(row => TextValue(row, "status"))
            .Where(status => status.Length > 0)
            .GroupBy(status => status)
            .OrderByDescending(group => group.Count())
            .Select(group => new ReportSegment(
                Display.Label(group.Key),
                group.Count(),
                group.Count() == 1 ? UiText.T("{0} line", group.Count()) : UiText.T("{0} lines", group.Count()),
                StatusTone(group.Key)))
            .ToList();

        if (segments.Count > 0)
        {
            _segmentChart = new ReportSegmentChartData(UiText.T("Order lines by status"), UiText.T("{0} order lines", _rows.Count), segments);
        }
    }

    private void BuildOutstandingInvoicesVisuals()
    {
        var currency = _envelope?.Currency;
        var rows = _rows
            .Select(row =>
            {
                var open = TryGet(row, "openAmount", out var openElement) && TryMoney(openElement, out var openAmount, out var openCurrency)
                    ? (Amount: openAmount, Currency: openCurrency)
                    : (Amount: 0m, Currency: "");
                return new
                {
                    CustomerCode = TextValue(row, "customerCode"),
                    CustomerName = TextValue(row, "customerName"),
                    Open = open.Amount,
                    Currency = open.Currency,
                    DaysOverdue = IntValue(row, "daysOverdue"),
                };
            })
            .ToList();

        var currencies = rows.Select(row => row.Currency).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        currency = currencies.Count == 1 ? currencies[0] : currencies.Count == 0 ? currency : null;

        if (currency is null)
        {
            var overdueCount = rows.Count(row => row.DaysOverdue > 0);
            var oldest = rows.Count == 0 ? 0 : rows.Max(row => row.DaysOverdue);
            _metrics =
            [
                new(UiText.T("Open amount"), UiText.T("Multiple currencies"), rows.Count == 1 ? UiText.T("{0} invoice", rows.Count) : UiText.T("{0} invoices", rows.Count)),
                new(UiText.T("Overdue"), UiText.T("Multiple currencies"), overdueCount == 1 ? UiText.T("{0} invoice past due", overdueCount) : UiText.T("{0} invoices past due", overdueCount), overdueCount > 0 ? "danger" : null),
                new(UiText.T("Oldest overdue"), oldest > 0 ? UiText.T("{0} days", oldest) : UiText.T("None"), oldest > 0 ? UiText.T("Past due date") : UiText.T("Nothing past due"), oldest > 0 ? "warn" : null),
            ];
            return;
        }

        var openTotal = rows.Sum(row => row.Open);
        var overdueRows = rows.Where(row => row.DaysOverdue > 0).ToList();
        var overdueAmount = overdueRows.Sum(row => row.Open);
        var maxOverdue = rows.Count == 0 ? 0 : rows.Max(row => row.DaysOverdue);

        _metrics =
        [
            new(UiText.T("Open amount"), FormatMoney(openTotal, currency), rows.Count == 1 ? UiText.T("{0} invoice", rows.Count) : UiText.T("{0} invoices", rows.Count)),
            new(UiText.T("Overdue"), FormatMoney(overdueAmount, currency), overdueRows.Count == 1 ? UiText.T("{0} invoice past due", overdueRows.Count) : UiText.T("{0} invoices past due", overdueRows.Count), overdueRows.Count > 0 ? "danger" : null),
            new(UiText.T("Oldest overdue"), maxOverdue > 0 ? UiText.T("{0} days", maxOverdue) : UiText.T("None"), maxOverdue > 0 ? UiText.T("Past due date") : UiText.T("Nothing past due"), maxOverdue > 0 ? "warn" : null),
        ];

        var top = rows
            .Where(row => row.Open != 0)
            .GroupBy(row => row.CustomerCode)
            .Select(group => new
            {
                Code = group.Key,
                Name = group.First().CustomerName,
                Open = group.Sum(row => row.Open),
            })
            .OrderByDescending(group => group.Open)
            .ToList();

        var shown = top.Take(8).ToList();

        if (shown.Count > 0)
        {
            _rankedItems = shown.Select(group => new RankedBars.Item($"{group.Code} · {group.Name}", group.Open)).ToList();
            _rankedCaption = top.Count > 8
                ? UiText.T("Open amount · top 8 of {0} customers", top.Count)
                : top.Count == 1 ? UiText.T("Open amount · {0} customer", top.Count) : UiText.T("Open amount · {0} customers", top.Count);
            _rankedFormat = value => FormatMoney(value, currency);
        }
    }

    private void BuildProductionOutputVisuals()
    {
        var planned = AggregateQuantity("plannedQuantity");
        var output = AggregateQuantity("actualQuantity");
        var scrap = AggregateQuantity("scrapQuantity");
        var yields = _rows
            .Select(row => TryGet(row, "yieldPercentage", out var yield) && TryNumber(yield, out var yieldValue) ? yieldValue : (decimal?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToList();
        var averageYield = _yieldPercent ?? (yields.Count > 0 ? yields.Average() : (decimal?)null);

        _metrics =
        [
            new(UiText.T("Orders"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Production orders")),
            new(UiText.T("Open orders"), (_openOrders ?? 0).ToString(CultureInfo.InvariantCulture), UiText.T("Orders with no output in period")),
            new(UiText.T("Planned"), QuantityAggregateText(planned), UiText.T("Planned output")),
            new(UiText.T("Actual output"), QuantityAggregateText(output), UiText.T("Good output reported")),
            new(UiText.T("Scrap"), QuantityAggregateText(scrap), _scrapKpi is null ? UiText.T("Scrapped quantity") : UiText.T("{0} v{1}", _scrapKpi.Code, _scrapKpi.Version), scrap.Value is > 0 ? "warn" : null),
            new(UiText.T("Yield"), averageYield is null ? "—" : FormatPercent(averageYield.Value), _kpi is null ? UiText.T("Actual output ÷ actual input") : UiText.T("{0} v{1}", _kpi.Code, _kpi.Version)),
        ];

        var (rows, uom, mixed) = CommonUnitRows("plannedQuantity", "actualQuantity");
        var top = rows
            .OrderByDescending(row => row.Planned)
            .Take(8)
            .ToList();

        if (top.Count > 0)
        {
            _pairedChart = new ReportPairedChartData(
                UiText.T("Planned vs reported output"),
                (mixed ? UiText.T("{0} orders · ", uom) : "") + (rows.Count > 8 ? UiText.T("top 8 of {0} orders", rows.Count) : rows.Count == 1 ? UiText.T("{0} order", rows.Count) : UiText.T("{0} orders", rows.Count)),
                UiText.T("Planned"),
                UiText.T("Output"),
                top.Select(row => new ReportPairedPoint(
                    $"{row.OrderNumber} · {row.ItemCode}",
                    FormatQuantity(row.Planned, uom),
                    row.Planned,
                    FormatQuantity(row.Output, uom),
                    row.Output)).ToList());
        }
    }

    private void BuildProductionVarianceVisuals()
    {
        var planned = AggregateQuantity("plannedOutputQuantity");
        var reported = AggregateQuantity("reportedOutputQuantity");
        var variance = planned.Value is not null && reported.Value is not null && !planned.Mixed && !reported.Mixed && planned.Uom == reported.Uom
            ? reported.Value.Value - planned.Value.Value
            : (decimal?)null;
        var varianceUom = variance is null ? "" : planned.Uom;
        var ordersWithVariance = _rows.Count(row =>
        {
            var material = TryGet(row, "materialVariance", out var materialElement) && TryQuantity(materialElement, out var materialValue, out _) ? materialValue : 0m;
            var output = TryGet(row, "outputVariance", out var outputElement) && TryQuantity(outputElement, out var outputValue, out _) ? outputValue : 0m;
            return material != 0 || output != 0;
        });
        var wip = SumMoney("wipValue");
        var outputValue = SumMoney("outputValue");
        var varianceValue = SumMoney("varianceValue");
        var hasVarianceValue = _rows.Any(row =>
            TryGet(row, "varianceValue", out var valueElement)
            && valueElement.ValueKind != JsonValueKind.Null
            && TryMoney(valueElement, out _, out _));

        _metrics =
        [
            new(UiText.T("Orders"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Production orders")),
            new(UiText.T("WIP value"), MoneyTotalText(wip), UiText.T("Accumulated actual WIP")),
            new(UiText.T("Output value"), MoneyTotalText(outputValue), UiText.T("Output valued at cost")),
            new(UiText.T("Variance value"), hasVarianceValue ? MoneyTotalText(varianceValue) : "—", hasVarianceValue ? UiText.T("WIP minus output at close") : UiText.T("No closed orders in period"), !hasVarianceValue || varianceValue.Currency is null ? null : varianceValue.Amount > 0 ? "danger" : varianceValue.Amount < 0 ? "success" : null),
            new(UiText.T("Output variance"), variance is null ? UiText.T("Multiple units") : SignedQuantity(variance.Value, varianceUom), UiText.T("Reported minus planned"), variance is null || variance == 0 ? null : variance > 0 ? "success" : "danger"),
            new(UiText.T("Orders with variance"), ordersWithVariance.ToString(CultureInfo.InvariantCulture), UiText.T("Material or output variance")),
        ];

        var (rows, uom, mixed) = CommonUnitRows("plannedOutputQuantity", "reportedOutputQuantity");
        var varying = rows
            .Where(row => row.OutputVariance != 0)
            .OrderByDescending(row => Math.Abs(row.OutputVariance))
            .ToList();
        var points = varying.Take(8).ToList();

        if (points.Count > 0 && uom.Length > 0)
        {
            _rankedItems = points
                .Select(row => new RankedBars.Item(row.OrderNumber, row.OutputVariance))
                .ToList();
            _rankedCaption = UiText.T("Output variance by order · reported minus planned")
                + (mixed ? UiText.T(" · {0} orders", uom) : "")
                + (varying.Count > 8 ? UiText.T(" · top 8 of {0} orders", varying.Count) : varying.Count == 1 ? UiText.T(" · {0} order", varying.Count) : UiText.T(" · {0} orders", varying.Count));
            _rankedFormat = value => SignedQuantity(value, uom);
            _rankedToneBySign = true;
        }
    }

    private void BuildOpenPurchaseOrdersVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                SupplierCode = TextValue(row, "supplierCode"),
                SupplierName = TextValue(row, "supplierName"),
                State = TextValue(row, "deliveryState"),
                OpenValue = TryGet(row, "openValue", out var openElement) && TryMoney(openElement, out var openAmount, out var openCurrency)
                    ? (Amount: openAmount, Currency: openCurrency)
                    : (Amount: 0m, Currency: ""),
            })
            .ToList();
        var currencies = rows
            .Select(row => row.OpenValue.Currency)
            .Where(currency => currency.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var currency = currencies.Count == 1 ? currencies[0] : currencies.Count == 0 ? _envelope?.Currency : null;
        var overdue = rows.Where(row => row.State == "overdue").ToList();

        if (currency is null)
        {
            _metrics =
            [
                new(UiText.T("Open lines"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Open purchase order lines")),
                new(UiText.T("Overdue lines"), overdue.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Past promised date"), overdue.Count > 0 ? "danger" : null),
                new(UiText.T("Open value"), UiText.T("Multiple currencies"), UiText.T("Select one legal entity")),
            ];
        }
        else
        {
            _metrics =
            [
                new(UiText.T("Open lines"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Open purchase order lines")),
                new(UiText.T("Overdue lines"), overdue.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Past promised date"), overdue.Count > 0 ? "danger" : null),
                new(UiText.T("Open value"), FormatMoney(rows.Sum(row => row.OpenValue.Amount), currency), UiText.T("Remaining ordered value")),
                new(UiText.T("Overdue value"), FormatMoney(overdue.Sum(row => row.OpenValue.Amount), currency), UiText.T("Past promised date"), overdue.Count > 0 ? "warn" : null),
            ];
        }

        var states = rows
            .Where(row => row.State.Length > 0)
            .GroupBy(row => row.State)
            .OrderByDescending(group => group.Count())
            .Select(group => new ReportSegment(
                Display.Label(group.Key),
                group.Count(),
                group.Count() == 1 ? UiText.T("{0} line", group.Count()) : UiText.T("{0} lines", group.Count()),
                group.Key switch
                {
                    "overdue" => "danger",
                    "due_today" => "warn",
                    _ => "accent",
                }))
            .ToList();

        if (states.Count > 0)
        {
            _segmentChart = new ReportSegmentChartData(UiText.T("Open lines by delivery state"), UiText.T("{0} open lines", rows.Count), states);
        }

        if (currency is null)
        {
            return;
        }

        var suppliers = rows
            .GroupBy(row => row.SupplierCode)
            .Select(group => new
            {
                Code = group.Key,
                Name = group.First().SupplierName,
                Value = group.Sum(row => row.OpenValue.Amount),
            })
            .Where(item => item.Value != 0)
            .OrderByDescending(item => item.Value)
            .ToList();

        if (suppliers.Count > 0)
        {
            _rankedItems = suppliers
                .Take(8)
                .Select(item => new RankedBars.Item(item.Name.Length > 0 ? $"{item.Code} · {item.Name}" : item.Code, item.Value))
                .ToList();
            _rankedCaption = suppliers.Count > 8
                ? UiText.T("Open PO value by supplier · top 8 of {0}", suppliers.Count)
                : suppliers.Count == 1 ? UiText.T("Open PO value by supplier · {0} supplier", suppliers.Count) : UiText.T("Open PO value by supplier · {0} suppliers", suppliers.Count);
            _rankedFormat = value => FormatMoney(value, currency);
        }
    }

    private void BuildSalesMarginVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                CustomerCode = TextValue(row, "customerCode"),
                CustomerName = TextValue(row, "customerName"),
                Revenue = TryGet(row, "revenue", out var revenueElement) && TryMoney(revenueElement, out var revenueAmount, out var revenueCurrency)
                    ? (Amount: revenueAmount, Currency: revenueCurrency)
                    : (Amount: 0m, Currency: ""),
                Cost = TryGet(row, "cost", out var costElement) && TryMoney(costElement, out var costAmount, out _) ? costAmount : 0m,
                Margin = TryGet(row, "margin", out var marginElement) && TryMoney(marginElement, out var marginAmount, out _) ? marginAmount : 0m,
            })
            .ToList();
        var currencies = rows
            .Select(row => row.Revenue.Currency)
            .Where(currency => currency.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var currency = currencies.Count == 1 ? currencies[0] : currencies.Count == 0 ? _envelope?.Currency : null;

        if (currency is null)
        {
            var deliveries = _rows
                .Select(row => TextValue(row, "deliveryNumber"))
                .Where(number => number.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Count();

            _metrics =
            [
                new(UiText.T("Lines"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Delivered lines")),
                new(UiText.T("Deliveries"), deliveries.ToString(CultureInfo.InvariantCulture), UiText.T("Confirmed deliveries")),
                new(UiText.T("Revenue"), UiText.T("Multiple currencies"), UiText.T("Select one legal entity")),
            ];
            return;
        }

        var revenue = rows.Sum(row => row.Revenue.Amount);
        var cost = rows.Sum(row => row.Cost);
        var margin = revenue - cost;
        var marginPercent = revenue > 0 ? margin / revenue * 100 : (decimal?)null;

        _metrics =
        [
            new(UiText.T("Revenue"), FormatMoney(revenue, currency), rows.Count == 1 ? UiText.T("{0} delivered line", rows.Count) : UiText.T("{0} delivered lines", rows.Count)),
            new(UiText.T("Cost"), FormatMoney(cost, currency), UiText.T("Goods issued at cost")),
            new(UiText.T("Gross margin"), FormatMoney(margin, currency), marginPercent is null ? UiText.T("No revenue") : FormatPercent(marginPercent.Value), margin > 0 ? "success" : margin < 0 ? "danger" : null),
            new(UiText.T("Margin %"), marginPercent is null ? "—" : FormatPercent(marginPercent.Value), UiText.T("Gross margin ÷ revenue")),
        ];

        var ranked = rows
            .Where(row => row.Margin != 0)
            .GroupBy(row => row.CustomerCode)
            .Select(group => new
            {
                Code = group.Key,
                Name = group.First().CustomerName,
                Margin = group.Sum(row => row.Margin),
            })
            .OrderByDescending(item => item.Margin)
            .ToList();

        if (ranked.Count > 0)
        {
            _rankedItems = ranked
                .Take(8)
                .Select(item => new RankedBars.Item(item.Name.Length > 0 ? $"{item.Code} · {item.Name}" : item.Code, item.Margin))
                .ToList();
            _rankedCaption = ranked.Count > 8
                ? UiText.T("Gross margin by customer · top 8 of {0}", ranked.Count)
                : ranked.Count == 1 ? UiText.T("Gross margin by customer · {0} customer", ranked.Count) : UiText.T("Gross margin by customer · {0} customers", ranked.Count);
            _rankedFormat = value => FormatMoney(value, currency);
            _rankedToneBySign = true;
        }
    }

    private void BuildProductionScrapVisuals()
    {
        var records = _rows.Sum(row => IntValue(row, "recordCount"));
        var orders = _rows
            .Select(row => TextValue(row, "orderNumber"))
            .Where(number => number.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var reasons = _rows
            .Select(row => TextValue(row, "reasonCode"))
            .Where(reason => reason.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var quantity = AggregateQuantity("quantity");
        var rates = _rows
            .Select(row => TryGet(row, "ratePercentage", out var rate) && TryNumber(rate, out var rateValue) ? rateValue : (decimal?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToList();
        var averageRate = rates.Count > 0 ? rates.Average() : (decimal?)null;

        _metrics =
        [
            new(UiText.T("Records"), records.ToString(CultureInfo.InvariantCulture), UiText.T("Scrap and loss records")),
            new(UiText.T("Quantity"), QuantityAggregateText(quantity), UiText.T("Total scrapped or lost")),
            new(UiText.T("Orders"), orders.ToString(CultureInfo.InvariantCulture), UiText.T("Production orders affected")),
            new(UiText.T("Reasons"), reasons.ToString(CultureInfo.InvariantCulture), UiText.T("Distinct reason codes")),
            new(UiText.T("Avg rate"), averageRate is null ? "—" : FormatPercent(averageRate.Value), _kpi is null ? UiText.T("Scrap ÷ planned output") : UiText.T("{0} v{1}", _kpi.Code, _kpi.Version)),
        ];

        var kinds = _rows
            .Where(row => TextValue(row, "kind").Length > 0)
            .GroupBy(row => TextValue(row, "kind"))
            .OrderByDescending(group => group.Sum(row => IntValue(row, "recordCount")))
            .Select(group =>
            {
                var count = group.Sum(row => IntValue(row, "recordCount"));
                return new ReportSegment(
                    Display.Label(group.Key),
                    count,
                    count == 1 ? UiText.T("{0} record", count) : UiText.T("{0} records", count),
                    group.Key == "loss" ? "danger" : "warn");
            })
            .ToList();

        if (kinds.Count > 0)
        {
            _segmentChart = new ReportSegmentChartData(UiText.T("Scrap and loss records by kind"), UiText.T("{0} records", records), kinds);
        }

        var byReasonCount = _rows
            .Where(row => TextValue(row, "reasonCode").Length > 0)
            .GroupBy(row => TextValue(row, "reasonCode"))
            .Select(group => new
            {
                Reason = group.Key,
                Records = group.Sum(row => IntValue(row, "recordCount")),
                Quantity = group
                    .Select(row => TryGet(row, "quantity", out var element) && TryQuantity(element, out var value, out _) ? value : 0m)
                    .Sum(),
            })
            .ToList();

        if (byReasonCount.Count == 0)
        {
            return;
        }

        if (quantity.Value is not null && !quantity.Mixed && quantity.Uom.Length > 0)
        {
            var ranked = byReasonCount
                .OrderByDescending(item => item.Quantity)
                .Take(8)
                .Select(item => new RankedBars.Item(item.Reason, item.Quantity))
                .ToList();
            _rankedItems = ranked;
            _rankedCaption = UiText.T("Quantity by scrap reason · top 8");
            _rankedFormat = value => FormatQuantity(value, quantity.Uom);
        }
        else
        {
            var ranked = byReasonCount
                .OrderByDescending(item => item.Records)
                .Take(8)
                .Select(item => new RankedBars.Item(item.Reason, item.Records))
                .ToList();
            _rankedItems = ranked;
            _rankedCaption = UiText.T("Records by scrap reason · top 8");
            _rankedFormat = value => Display.Number(value);
        }
    }

    private void BuildQualityMetricsVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                Code = TextValue(row, "itemCode"),
                Name = TextValue(row, "itemName"),
                Inspections = IntValue(row, "inspectionCount"),
                Passed = IntValue(row, "passedInspectionCount"),
                Failed = IntValue(row, "failedInspectionCount"),
                OpenInspections = IntValue(row, "openInspectionCount"),
                OpenNcrs = IntValue(row, "openNonconformanceCount"),
                OverdueCapas = IntValue(row, "overdueCorrectiveActionCount"),
            })
            .ToList();
        var passed = rows.Sum(row => row.Passed);
        var failed = rows.Sum(row => row.Failed);
        var openInspections = rows.Sum(row => row.OpenInspections);
        var totalInspections = rows.Sum(row => row.Inspections);
        var completed = passed + failed;
        var passRate = completed > 0 ? 100m * passed / completed : (decimal?)null;
        var openNcrs = rows.Sum(row => row.OpenNcrs);
        var overdueCapas = rows.Sum(row => row.OverdueCapas);

        _metrics =
        [
            new(UiText.T("Inspections"), totalInspections.ToString(CultureInfo.InvariantCulture), rows.Count == 1 ? UiText.T("{0} item", rows.Count) : UiText.T("{0} items", rows.Count)),
            new(UiText.T("Pass rate"), passRate is null ? "—" : FormatPercent(passRate.Value), passRate is null ? UiText.T("No completed inspections") : UiText.T("{0} passed · {1} failed", passed, failed), passRate is null ? null : passRate >= 95m ? "success" : "warn"),
            new(UiText.T("Open inspections"), openInspections.ToString(CultureInfo.InvariantCulture), UiText.T("Pending or in progress")),
            new(UiText.T("Open NCRs"), openNcrs.ToString(CultureInfo.InvariantCulture), UiText.T("Nonconformances awaiting disposition"), openNcrs > 0 ? "warn" : null),
            new(UiText.T("Overdue CAPAs"), overdueCapas.ToString(CultureInfo.InvariantCulture), UiText.T("Open corrective actions past due"), overdueCapas > 0 ? "danger" : null),
        ];

        var segments = new List<ReportSegment>();
        if (passed > 0)
        {
            segments.Add(new ReportSegment(UiText.T("Passed"), passed, passed == 1 ? UiText.T("{0} inspection", passed) : UiText.T("{0} inspections", passed), "success"));
        }

        if (failed > 0)
        {
            segments.Add(new ReportSegment(UiText.T("Failed"), failed, failed == 1 ? UiText.T("{0} inspection", failed) : UiText.T("{0} inspections", failed), "danger"));
        }

        if (openInspections > 0)
        {
            segments.Add(new ReportSegment(UiText.T("Status.Open"), openInspections, openInspections == 1 ? UiText.T("{0} inspection", openInspections) : UiText.T("{0} inspections", openInspections), "warn"));
        }

        if (segments.Count > 0)
        {
            _segmentChart = new ReportSegmentChartData(UiText.T("Inspections by outcome"), UiText.T("{0} inspections", totalInspections), segments);
        }

        var openNcrItems = rows
            .Where(row => row.OpenNcrs > 0)
            .OrderByDescending(row => row.OpenNcrs)
            .ThenBy(row => row.Code, StringComparer.Ordinal)
            .ToList();

        if (openNcrItems.Count > 0)
        {
            _rankedItems = openNcrItems
                .Take(8)
                .Select(item => new RankedBars.Item(item.Name.Length > 0 ? $"{item.Code} · {item.Name}" : item.Code, item.OpenNcrs))
                .ToList();
            _rankedCaption = openNcrItems.Count > 8
                ? UiText.T("Open NCRs by item · top 8 of {0}", openNcrItems.Count)
                : openNcrItems.Count == 1 ? UiText.T("Open NCRs by item · {0} item", openNcrItems.Count) : UiText.T("Open NCRs by item · {0} items", openNcrItems.Count);
            _rankedFormat = value => value.ToString("0", CultureInfo.InvariantCulture);
        }
    }

    private void BuildGroupSummaryVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                Code = TextValue(row, "legalEntityCode"),
                Name = TextValue(row, "legalEntityName"),
                ActiveItems = IntValue(row, "activeItemCount"),
                OpenPo = IntValue(row, "openPurchaseOrderCount"),
                OpenSo = IntValue(row, "openSalesOrderCount"),
                Production = IntValue(row, "productionOrdersInProgress"),
            })
            .ToList();

        _metrics =
        [
            new(UiText.T("Legal entities"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("In scope")),
            new(UiText.T("Active items"), rows.Sum(row => row.ActiveItems).ToString(CultureInfo.InvariantCulture), UiText.T("Across entities")),
            new(UiText.T("Open sales orders"), rows.Sum(row => row.OpenSo).ToString(CultureInfo.InvariantCulture), UiText.T("Awaiting fulfillment")),
            new(UiText.T("Open purchase orders"), rows.Sum(row => row.OpenPo).ToString(CultureInfo.InvariantCulture), UiText.T("Awaiting receipt")),
            new(UiText.T("In production"), rows.Sum(row => row.Production).ToString(CultureInfo.InvariantCulture), UiText.T("Production orders in progress")),
        ];

        if (rows.Count > 0)
        {
            _pairedChart = new ReportPairedChartData(
                UiText.T("Open documents by legal entity"),
                rows.Count == 1 ? UiText.T("{0} entity", rows.Count) : UiText.T("{0} entities", rows.Count),
                UiText.T("Open sales orders"),
                UiText.T("Open purchase orders"),
                rows.Select(row => new ReportPairedPoint(
                    $"{row.Code} · {row.Name}",
                    row.OpenSo.ToString(CultureInfo.InvariantCulture),
                    row.OpenSo,
                    row.OpenPo.ToString(CultureInfo.InvariantCulture),
                    row.OpenPo)).ToList());
        }
    }

    private void BuildGroupFinancialVisuals()
    {
        var currency = _envelope?.Currency;
        var inventory = 0m;
        var wip = 0m;
        var receivable = 0m;
        var payable = 0m;
        var revenue = 0m;
        var hasTotal = false;

        if (_groupTotal is { } total && total.ValueKind == JsonValueKind.Object
            && TryGet(total, "inventoryValue", out var inventoryElement)
            && TryMoney(inventoryElement, out inventory, out var inventoryCurrency))
        {
            hasTotal = true;
            if (!string.IsNullOrWhiteSpace(inventoryCurrency))
            {
                currency = inventoryCurrency;
            }

            if (TryGet(total, "workInProgress", out var wipElement) && TryMoney(wipElement, out var wipAmount, out _))
            {
                wip = wipAmount;
            }

            if (TryGet(total, "accountsReceivable", out var receivableElement) && TryMoney(receivableElement, out var receivableAmount, out _))
            {
                receivable = receivableAmount;
            }

            if (TryGet(total, "accountsPayable", out var payableElement) && TryMoney(payableElement, out var payableAmount, out _))
            {
                payable = payableAmount;
            }

            if (TryGet(total, "revenue", out var revenueElement) && TryMoney(revenueElement, out var revenueAmount, out _))
            {
                revenue = revenueAmount;
            }
        }

        if (!hasTotal)
        {
            inventory = _rows.Sum(row => TryGet(row, "inventoryValue", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
            wip = _rows.Sum(row => TryGet(row, "workInProgress", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
            receivable = _rows.Sum(row => TryGet(row, "accountsReceivable", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
            payable = _rows.Sum(row => TryGet(row, "accountsPayable", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
            revenue = _rows.Sum(row => TryGet(row, "revenue", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
        }

        _metrics =
        [
            new(UiText.T("Legal entities"), _rows.Count.ToString(CultureInfo.InvariantCulture), _consolidation == false ? UiText.T("Not consolidated") : UiText.T("In scope")),
            new(UiText.T("Inventory value"), FormatMoney(inventory, currency), UiText.T("Inventory control balance")),
            new(UiText.T("Work in progress"), FormatMoney(wip, currency), UiText.T("WIP control balance")),
            new(UiText.T("Accounts receivable"), FormatMoney(receivable, currency), UiText.T("AR control balance")),
            new(UiText.T("Accounts payable"), FormatMoney(payable, currency), UiText.T("AP control balance")),
            new(UiText.T("Revenue"), FormatMoney(revenue, currency), UiText.T("Month to date")),
        ];

        var lineSets = new (string Label, decimal Value)[]
        {
            (UiText.T("Inventory"), inventory),
            (UiText.T("WIP"), wip),
            (UiText.T("Receivable"), receivable),
            (UiText.T("Payable"), payable),
            (UiText.T("Revenue"), revenue),
        };

        if (currency is not null && lineSets.Any(item => item.Value != 0))
        {
            _rankedItems = lineSets.Select(item => new RankedBars.Item(item.Label, item.Value)).ToList();
            _rankedCaption = _eliminations == "none"
                ? UiText.T("Group totals by line set · arithmetic sum, no eliminations")
                : UiText.T("Group totals by line set");
            _rankedFormat = value => FormatMoney(value, currency);
            _rankedToneBySign = true;
        }
    }

    private void BuildFinancialStatementVisuals()
    {
        var currency = _envelope?.Currency;
        var sections = ArrayOf(_sections)
            .Select(section => new
            {
                Key = TextValue(section, "section"),
                Amount = TryGet(section, "amount", out var amountElement) && TryMoney(amountElement, out var amount, out var amountCurrency)
                    ? (Amount: amount, Currency: amountCurrency)
                    : (Amount: 0m, Currency: ""),
            })
            .Where(section => section.Key.Length > 0)
            .ToList();

        if (_resultStatement == "trial-balance")
        {
            var debit = _totalDebit is { } debitElement && TryMoney(debitElement, out var debitAmount, out var debitCurrency) ? debitAmount : 0m;
            var credit = _totalCredit is { } creditElement && TryMoney(creditElement, out var creditAmount, out _) ? creditAmount : 0m;
            var difference = debit - credit;
            var activeAccounts = _rows.Count(row => !(TryGet(row, "excluded", out var excluded) && excluded.ValueKind == JsonValueKind.True));

            if (_totalDebit is { } totalDebitElement && TryMoney(totalDebitElement, out _, out var totalCurrency) && !string.IsNullOrWhiteSpace(totalCurrency))
            {
                currency = totalCurrency;
            }

            _metrics =
            [
                new(UiText.T("Total debit"), FormatMoney(debit, currency), UiText.T("Posted entries in period")),
                new(UiText.T("Total credit"), FormatMoney(credit, currency), UiText.T("Posted entries in period")),
                new(UiText.T("Difference"), difference == 0 ? UiText.T("Balanced") : FormatMoney(difference, currency), difference == 0 ? UiText.T("Debits equal credits") : UiText.T("Debits do not equal credits"), difference == 0 ? "success" : "danger"),
                new(UiText.T("Accounts"), activeAccounts.ToString(CultureInfo.InvariantCulture), UiText.T("Accounts with postings")),
            ];

            var activity = _rows
                .Select(row =>
                {
                    var type = TextValue(row, "accountType");
                    var debitValue = TryGet(row, "debit", out var debitElement) && TryMoney(debitElement, out var debitAmount, out _) ? debitAmount : 0m;
                    var creditValue = TryGet(row, "credit", out var creditElement) && TryMoney(creditElement, out var creditAmount, out _) ? creditAmount : 0m;
                    return new { Type = type, Activity = debitValue + creditValue };
                })
                .Where(row => row.Type.Length > 0)
                .GroupBy(row => row.Type)
                .Select(group => new
                {
                    Type = group.Key,
                    Activity = group.Sum(row => row.Activity),
                })
                .Where(group => group.Activity != 0)
                .OrderByDescending(group => group.Activity)
                .ToList();

            if (activity.Count > 0)
            {
                _rankedItems = activity.Select(group => new RankedBars.Item(Display.Label(group.Type), group.Activity)).ToList();
                _rankedCaption = UiText.T("Debit and credit activity by account type");
                _rankedFormat = value => FormatMoney(value, currency);
            }

            return;
        }

        decimal SectionAmount(string key)
        {
            var section = sections.FirstOrDefault(section => section.Key == key);
            return section is null ? 0m : section.Amount.Amount;
        }

        if (_resultStatement == "cash-flow")
        {
            var operating = SectionAmount("operating");
            var investing = SectionAmount("investing");
            var financing = SectionAmount("financing");
            var netChange = _netAmount is { } netElement && TryMoney(netElement, out var netAmount, out _)
                ? netAmount
                : SectionAmount("net_change_cash");
            var opening = SectionAmount("opening_cash");
            var closing = SectionAmount("closing_cash");
            var cashCheck = opening + netChange - closing;

            _metrics =
            [
                new(UiText.T("Operating"), FormatMoney(operating, currency), UiText.T("Operating cash flow")),
                new(UiText.T("Investing"), FormatMoney(investing, currency), UiText.T("Investing cash flow")),
                new(UiText.T("Financing"), FormatMoney(financing, currency), UiText.T("Financing cash flow")),
                new(UiText.T("Net change"), FormatMoney(netChange, currency), netChange >= 0 ? UiText.T("Cash increase for the period") : UiText.T("Cash decrease for the period"), netChange >= 0 ? "success" : "danger"),
                new(UiText.T("Opening cash"), FormatMoney(opening, currency), UiText.T("Bank balances before the period")),
                new(UiText.T("Closing cash"), FormatMoney(closing, currency), cashCheck == 0 ? UiText.T("Opening plus net change") : UiText.T("Opening plus net change differs"), cashCheck == 0 ? "success" : "danger"),
            ];

            var cashSections = sections
                .Where(section => section.Key is "operating" or "investing" or "financing")
                .ToList();

            if (cashSections.Count > 0)
            {
                _rankedItems = cashSections
                    .Select(section => new RankedBars.Item(SectionLabel(section.Key), section.Amount.Amount))
                    .ToList();
                _rankedCaption = UiText.T("Cash flow by activity");
                _rankedFormat = value => FormatMoney(value, currency);
                _rankedToneBySign = true;
            }

            return;
        }

        if (_resultStatement == "income-statement")
        {
            var revenue = SectionAmount("revenue");
            var expense = SectionAmount("expense");
            var netIncome = _netAmount is { } netElement && TryMoney(netElement, out var netAmount, out _) ? netAmount : SectionAmount("net_income");

            _metrics =
            [
                new(UiText.T("Revenue"), FormatMoney(revenue, currency), UiText.T("Statement revenue")),
                new(UiText.T("Expenses"), FormatMoney(expense, currency), UiText.T("Statement expenses")),
                new(UiText.T("Net income"), FormatMoney(netIncome, currency), netIncome >= 0 ? UiText.T("Profit for the period") : UiText.T("Loss for the period"), netIncome >= 0 ? "success" : "danger"),
            ];

            var chartSections = sections
                .Where(section => section.Key is "revenue" or "expense" or "net_income")
                .ToList();

            if (chartSections.Count > 0)
            {
                _rankedItems = chartSections.Select(section => new RankedBars.Item(SectionLabel(section.Key), section.Amount.Amount)).ToList();
                _rankedCaption = UiText.T("Statement sections");
                _rankedFormat = value => FormatMoney(value, currency);
                _rankedToneBySign = true;
            }

            return;
        }

        var assets = SectionAmount("assets");
        var liabilities = SectionAmount("liabilities");
        var equity = SectionAmount("equity");
        var check = assets - (liabilities + equity);

        _metrics =
        [
            new(UiText.T("Assets"), FormatMoney(assets, currency), UiText.T("As of period end")),
            new(UiText.T("Liabilities"), FormatMoney(liabilities, currency), UiText.T("As of period end")),
            new(UiText.T("Equity"), FormatMoney(equity, currency), UiText.T("As of period end")),
            new(UiText.T("Balance check"), check == 0 ? UiText.T("Balanced") : FormatMoney(check, currency), check == 0 ? UiText.T("Assets equal liabilities and equity") : UiText.T("Assets do not equal liabilities and equity"), check == 0 ? "success" : "danger"),
        ];

        var balanceSections = sections
            .Where(section => section.Key is "assets" or "liabilities" or "equity")
            .ToList();

        if (balanceSections.Count > 0)
        {
            _rankedItems = balanceSections.Select(section => new RankedBars.Item(SectionLabel(section.Key), section.Amount.Amount)).ToList();
            _rankedCaption = UiText.T("Balance sheet sections");
            _rankedFormat = value => FormatMoney(value, currency);
        }
    }

    private (decimal? Value, string Uom, bool Mixed) AggregateQuantity(string path)
    {
        var values = new List<(decimal Value, string Uom)>();

        foreach (var row in _rows)
        {
            if (TryGet(row, path, out var quantity) && TryQuantity(quantity, out var value, out var uom))
            {
                values.Add((value, uom));
            }
        }

        if (values.Count == 0)
        {
            return (null, "", false);
        }

        var units = values.Select(value => value.Uom).Where(uom => !string.IsNullOrWhiteSpace(uom)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (units.Count > 1)
        {
            return (null, "multiple units", true);
        }

        return (values.Sum(value => value.Value), units.FirstOrDefault() ?? "", false);
    }

    private string QuantityAggregateText((decimal? Value, string Uom, bool Mixed) aggregate)
    {
        if (aggregate.Mixed)
        {
            return UiText.T("Multiple units");
        }

        if (aggregate.Value is null)
        {
            return "—";
        }

        return aggregate.Uom.Length == 0
            ? Display.Number(aggregate.Value.Value)
            : FormatQuantity(aggregate.Value.Value, aggregate.Uom);
    }

    private (List<(string OrderNumber, string ItemCode, decimal Planned, decimal Output, decimal OutputVariance)> Rows, string Uom, bool Mixed) CommonUnitRows(string plannedPath, string outputPath)
    {
        var rows = new List<(string OrderNumber, string ItemCode, decimal Planned, decimal Output, decimal OutputVariance, string Uom)>();

        foreach (var row in _rows)
        {
            if (TryGet(row, plannedPath, out var plannedElement)
                && TryGet(row, outputPath, out var outputElement)
                && TryQuantity(plannedElement, out var planned, out var plannedUom)
                && TryQuantity(outputElement, out var output, out _)
                && !string.IsNullOrWhiteSpace(plannedUom)
                && plannedUom != "mixed")
            {
                var variance = output - planned;
                rows.Add((TextValue(row, "orderNumber"), TextValue(row, "itemCode"), planned, output, variance, plannedUom));
            }
        }

        var uom = rows
            .GroupBy(row => row.Uom, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .FirstOrDefault() ?? "";

        var mixed = rows.Select(row => row.Uom).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;

        if (uom.Length == 0)
        {
            return ([], "", false);
        }

        var filtered = rows
            .Where(row => string.Equals(row.Uom, uom, StringComparison.OrdinalIgnoreCase))
            .Select(row => (row.OrderNumber, row.ItemCode, row.Planned, row.Output, row.OutputVariance))
            .ToList();

        return (filtered, uom, mixed);
    }

    private List<JsonElement> OrderedRows()
    {
        var rows = _rows.AsEnumerable();

        if (_sortColumn.Length > 0 && _columns.Any(column => column.Path == _sortColumn))
        {
            var path = _sortColumn;
            var comparer = Comparer<JsonElement>.Create((left, right) => CompareCells(left, right, path));
            rows = _sortDescending
                ? rows.OrderByDescending(row => row, comparer)
                : rows.OrderBy(row => row, comparer);
        }

        return rows.ToList();
    }

    private List<JsonElement> PageRows(List<JsonElement> ordered)
    {
        var pageCount = PageCount(ordered);
        if (_page > pageCount)
        {
            _page = pageCount;
        }

        var start = (_page - 1) * PageSize;
        return ordered.Skip(start).Take(PageSize).ToList();
    }

    private int PageCount(List<JsonElement> ordered) => Math.Max(1, (int)Math.Ceiling(ordered.Count / (double)PageSize));

    private void SortBy(string field)
    {
        if (_sortColumn == field)
        {
            _sortDescending = !_sortDescending;
        }
        else
        {
            _sortColumn = field;
            _sortDescending = false;
        }

        _page = 1;
    }

    private void PreviousPage()
    {
        if (_page > 1)
        {
            _page--;
        }
    }

    private void NextPage()
    {
        if (_page < PageCount(OrderedRows()))
        {
            _page++;
        }
    }

    private static int CompareCells(JsonElement left, JsonElement right, string path)
    {
        var hasLeft = TryGet(left, path, out var leftValue);
        var hasRight = TryGet(right, path, out var rightValue);

        if (!hasLeft && !hasRight)
        {
            return 0;
        }

        if (!hasLeft)
        {
            return -1;
        }

        if (!hasRight)
        {
            return 1;
        }

        if (TryNumericValue(leftValue, out var leftNumber) && TryNumericValue(rightValue, out var rightNumber))
        {
            return leftNumber.CompareTo(rightNumber);
        }

        return string.Compare(Raw(leftValue), Raw(rightValue), StringComparison.OrdinalIgnoreCase);
    }

    private string Cell(JsonElement row, ReportColumn column) =>
        TryGet(row, column.Path, out var value) ? FormatValue(value, column) : "";

    private string FormatValue(JsonElement value, ReportColumn column)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "";
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            if (TryMoney(value, out var amount, out var currency))
            {
                return FormatMoney(amount, string.IsNullOrWhiteSpace(currency) ? _envelope?.Currency : currency);
            }

            if (TryQuantity(value, out var quantity, out var uom))
            {
                return FormatQuantity(quantity, uom);
            }

            return Raw(value);
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString() ?? "";

            if (column.Path is "occurredAt" or "postedAt" or "createdAt" or "completedAt" or "lastRecordedAt"
                or "countedAt" or "expiresAt" or "lastMovementAt"
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
            {
                return Display.TimestampInZone(timestamp, CurrentTimezone);
            }

            if (column.Path is "movementType" or "direction" or "sourceType" or "sourceModule" or "exclusionReason" or "accountType" or "normalBalance" or "kind")
            {
                return Display.Label(text);
            }

            if (column.Path == "bucket")
            {
                return BucketLabel(text);
            }

            if (column.Path == "lastReceiptDate" && text.Length == 0)
            {
                return UiText.T("No receipt on record");
            }

            if (column.Header.EndsWith("%", StringComparison.Ordinal) && TryNumber(value, out var percent))
            {
                return FormatPercent(percent);
            }

            if (column.Path == "documentNumber" && Guid.TryParse(text, out _))
            {
                return text[..8];
            }

            return text;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
        {
            if (column.Header.EndsWith("%", StringComparison.Ordinal))
            {
                return FormatPercent(number);
            }

            return Display.Number(number);
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => UiText.T("Yes"),
            JsonValueKind.False => UiText.T("No"),
            _ => Raw(value),
        };
    }

    private string FormatMoney(decimal amount, string? currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            return Display.Number(amount);
        }

        return Display.Money(amount, currency);
    }

    private (decimal Amount, string? Currency) SumMoney(string path)
    {
        var total = 0m;
        var currencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in _rows)
        {
            if (TryGet(row, path, out var element) && TryMoney(element, out var amount, out var currency))
            {
                total += amount;

                if (!string.IsNullOrWhiteSpace(currency))
                {
                    currencies.Add(currency);
                }
            }
        }

        if (currencies.Count == 1)
        {
            return (total, currencies.First());
        }

        return currencies.Count == 0 ? (total, _envelope?.Currency) : (total, null);
    }

    private string MoneyTotalText((decimal Amount, string? Currency) total) =>
        total.Currency is null ? UiText.T("Multiple currencies") : FormatMoney(total.Amount, total.Currency);

    private static string FormatQuantity(decimal value, string uom) =>
        uom == "mixed"
            ? UiText.T("Multiple units")
            : Display.Quantity(new QuantityValue(value.ToString("0.######", CultureInfo.InvariantCulture), uom));

    private static string SignedQuantity(decimal value, string uom)
    {
        var prefix = value > 0 ? "+" : "";
        return $"{prefix}{FormatQuantity(value, uom)}";
    }

    private static string FormatPercent(decimal value) =>
        $"{value.ToString("0.##", CultureInfo.InvariantCulture)}%";

    private static string BucketLabel(string bucket) => bucket switch
    {
        "0_30" => UiText.T("0–30 days"),
        "31_60" => UiText.T("31–60 days"),
        "61_90" => UiText.T("61–90 days"),
        "91_180" => UiText.T("91–180 days"),
        "over_180" => UiText.T("Over 180 days"),
        _ => Display.Label(bucket),
    };

    private static string SectionLabel(string section) => section.ToLowerInvariant() switch
    {
        "expense" => UiText.T("Expenses"),
        "net_income" => UiText.T("Net income"),
        "liabilities_and_equity" => UiText.T("Liabilities and equity"),
        "operating" => UiText.T("Operating"),
        "investing" => UiText.T("Investing"),
        "financing" => UiText.T("Financing"),
        "net_change_cash" => UiText.T("Net change in cash"),
        "opening_cash" => UiText.T("Opening cash"),
        "closing_cash" => UiText.T("Closing cash"),
        _ => Display.Label(section),
    };

    private static string StatementLabel(string statement) => statement switch
    {
        "income-statement" => UiText.T("Income statement"),
        "balance-sheet" => UiText.T("Balance sheet"),
        "cash-flow" => UiText.T("Cash flow"),
        _ => UiText.T("Trial balance"),
    };

    private static string StatusTone(string status) => status switch
    {
        "cancelled" or "rejected" => "danger",
        "partially_reserved" or "reserved" or "partially_delivered" => "warn",
        "delivered" or "partially_invoiced" or "invoiced" or "closed" => "success",
        "draft" => "muted",
        _ => "accent",
    };

    private static string Raw(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => UiText.T("Yes"),
        JsonValueKind.False => UiText.T("No"),
        JsonValueKind.Null => "",
        JsonValueKind.Object => Nested(value),
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(Raw)),
        _ => value.GetRawText(),
    };

    private static string Nested(JsonElement value)
    {
        if (value.TryGetProperty("value", out var quantity) && value.TryGetProperty("uom", out var uom))
        {
            return $"{Raw(quantity)} {uom.GetString()}";
        }

        if (value.TryGetProperty("amount", out var amount) && value.TryGetProperty("currency", out var currency))
        {
            return $"{Raw(amount)} {currency.GetString()}";
        }

        return string.Join(" · ", value.EnumerateObject().Select(property => $"{property.Name}: {Raw(property.Value)}"));
    }

    private static bool TryGet(JsonElement row, string path, out JsonElement value)
    {
        value = row;

        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        foreach (var part in path.Split('.'))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryNumber(JsonElement value, out decimal number)
    {
        number = 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetDecimal(out number),
            JsonValueKind.String => decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out number),
            JsonValueKind.Object when value.TryGetProperty("amount", out var amount) => TryNumber(amount, out number),
            JsonValueKind.Object when value.TryGetProperty("value", out var quantity) => TryNumber(quantity, out number),
            _ => false,
        };
    }

    private static bool TryNumericValue(JsonElement value, out decimal number)
    {
        if (TryMoney(value, out number, out _))
        {
            return true;
        }

        if (TryQuantity(value, out number, out _))
        {
            return true;
        }

        return TryNumber(value, out number);
    }

    private static bool TryMoney(JsonElement value, out decimal amount, out string currency)
    {
        amount = 0;
        currency = "";

        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("amount", out var amountElement)
            || !TryNumber(amountElement, out amount))
        {
            return false;
        }

        if (value.TryGetProperty("currency", out var currencyElement) && currencyElement.ValueKind == JsonValueKind.String)
        {
            currency = currencyElement.GetString() ?? "";
        }

        return true;
    }

    private static bool TryQuantity(JsonElement value, out decimal quantity, out string uom)
    {
        quantity = 0;
        uom = "";

        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("value", out var valueElement)
            || !TryNumber(valueElement, out quantity))
        {
            return false;
        }

        if (value.TryGetProperty("uom", out var uomElement) && uomElement.ValueKind == JsonValueKind.String)
        {
            uom = uomElement.GetString() ?? "";
        }

        return true;
    }

    private static IEnumerable<JsonElement> ArrayOf(JsonElement? element) =>
        element is { } value && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];

    private static string TextValue(JsonElement element, string path) =>
        TryGet(element, path, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : value.ValueKind == JsonValueKind.Number
                ? value.GetRawText()
                : "";

    private static int IntValue(JsonElement element, string path) =>
        TryGet(element, path, out var value) && TryNumber(value, out var number) ? (int)number : 0;

    private static bool IsStatusColumn(ReportColumn column) =>
        string.Equals(column.Header, "Status", StringComparison.OrdinalIgnoreCase);

    private bool IsNumericColumn(ReportColumn column)
    {
        foreach (var row in _rows)
        {
            if (TryGet(row, column.Path, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                return TryNumericValue(value, out _);
            }
        }

        return false;
    }

    private static bool IsIdentifierColumn(ReportColumn column) => column.Header is
        "Item" or "Lot" or "Order" or "Delivery" or "Invoice" or "Document" or "Account" or "Supplier" or "Customer" or "Warehouse" or "Location";

    private static bool IsNumericValue(JsonElement value) => TryNumericValue(value, out _);

    private static TimeZoneInfo ResolveZone(string? timeZone) =>
        !string.IsNullOrWhiteSpace(timeZone) && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? zone
            : TimeZoneInfo.Utc;

    private async Task ExportCsvAsync()
    {
        if (_envelope is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var entityPart = _envelope.LegalEntityIds.Count == 1
            ? _entities.FirstOrDefault(entity => entity.Id == _envelope.LegalEntityIds[0])?.Code ?? "entity"
            : "group";
        var statementPart = _resultStatement.Length > 0 ? $"-{_resultStatement}" : "";
        var fileName = $"{SelectedReport.Key}{statementPart}-{Slug(entityPart)}-{now:yyyyMMdd-HHmmss}.csv";

        var metadata = new List<IReadOnlyList<string>>
        {
            new[] { UiText.T("Report"), _resultHeading },
            new[] { UiText.T("Legal entities"), EntityCodes(_envelope.LegalEntityIds) },
            new[] { UiText.T("Currency"), CurrencyText(_envelope) },
            new[] { UiText.T("Scope"), _runScope },
            new[] { UiText.T("Source"), Display.Label(_envelope.Source) },
            new[] { UiText.T("Freshness"), Display.Label(_envelope.Freshness) },
            new[] { UiText.T("Generated"), Display.Timestamp(_runAt ?? now) },
        };

        foreach (var metric in _metrics)
        {
            metadata.Add([metric.Label, metric.Detail is { Length: > 0 } ? $"{metric.Value} ({metric.Detail})" : metric.Value]);
        }

        var content = CsvExport.Build([UiText.T("Field"), UiText.T("Value")], metadata);

        if (_genealogy is { } genealogy)
        {
            var headers = new List<string> { UiText.T("Relation"), UiText.T("Depth"), UiText.T("Lot"), UiText.T("Item"), UiText.T("Quantity"), UiText.T("Source"), UiText.T("Production order"), UiText.T("Created") };
            var rows = genealogy.Parents.Select(link => GenealogyCsvRow(UiText.T("Parent"), link))
                .Concat(genealogy.Children.Select(link => GenealogyCsvRow(UiText.T("Child"), link)))
                .ToList();
            content += Environment.NewLine + CsvExport.Build(headers, rows).TrimStart('\uFEFF');
        }
        else if (_columns.Count > 0 && _rows.Count > 0)
        {
            var headers = _columns.Select(column => UiText.T(column.Header)).ToList();
            var rows = OrderedRows()
                .Select(row => (IReadOnlyList<string>)_columns.Select(column => Cell(row, column)).ToList())
                .ToList();
            content += Environment.NewLine + CsvExport.Build(headers, rows).TrimStart('\uFEFF');
        }

        await JS.InvokeVoidAsync("mwShell.downloadText", fileName, content, "text/csv;charset=utf-8");
    }

    private IReadOnlyList<string> GenealogyCsvRow(string relation, LotGenealogyLink link) =>
    [
        relation,
        link.Depth.ToString(CultureInfo.InvariantCulture),
        link.LotCode,
        $"{link.ItemCode} · {link.ItemName}",
        FormatQuantity(link.Quantity.Amount, link.Quantity.Uom),
        Display.Label(link.SourceType),
        ShortId(link.ProductionOrderId),
        Display.TimestampInZone(link.CreatedAt, CurrentTimezone),
    ];

    private static string Slug(string value) =>
        new(value.ToLowerInvariant().Where(character => char.IsLetterOrDigit(character) || character == '-').ToArray());

    private string EntityCodes(IReadOnlyList<Guid> legalEntityIds) =>
        string.Join(", ", legalEntityIds.Select(id =>
            _entities.FirstOrDefault(x => x.Id == id) is { } entity ? entity.Code : id.ToString()[..8]));

    private static string CurrencyText(ReportEnvelope envelope) =>
        !string.IsNullOrWhiteSpace(envelope.Currency)
            ? envelope.Currency!
            : envelope.LegalEntityIds.Count > 1 ? UiText.T("Multiple currencies") : UiText.T("None");

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private string EmptyScopeMessage()
    {
        var entity = SelectedEntityId is { } id
            ? _entities.FirstOrDefault(item => item.Id == id)?.Code ?? UiText.T("this entity")
            : UiText.T("this scope");

        return SelectedReport.Filter switch
        {
            ReportFilter.Period => UiText.T("No rows for {0} between {1} and {2}.", entity, _from.Trim(), _to.Trim()),
            ReportFilter.AsOf => UiText.T("No rows for {0} as of {1}.", entity, _asOf.Trim()),
            _ => UiText.T("The report returned no row for this scope."),
        };
    }

    private async Task TryEntityAsync(Guid entityId)
    {
        _entitySelection = entityId.ToString();
        Scope.Remember(entityId);
        await RunReportAsync();
    }

    private async Task ResetRangeAsync()
    {
        if (SelectedReport.Filter == ReportFilter.AsOf)
        {
            _asOf = Today();
        }
        else
        {
            _from = YearStart();
            _to = Today();
        }

        await RunReportAsync();
    }

    private string ResetRangeLabel => SelectedReport.Filter == ReportFilter.AsOf
        ? UiText.T("Reset to today")
        : UiText.T("Reset to year to date");

    private void ToggleVariance(string orderNumber) =>
        _expandedVarianceOrder = _expandedVarianceOrder == orderNumber ? null : orderNumber;

    private string QuantityCell(JsonElement element, string path) =>
        TryGet(element, path, out var value) && TryQuantity(value, out var quantity, out var uom)
            ? FormatQuantity(quantity, uom)
            : "";

    private string MoneyCell(JsonElement element, string path) =>
        TryGet(element, path, out var value) && TryMoney(value, out var amount, out var currency)
            ? FormatMoney(amount, string.IsNullOrWhiteSpace(currency) ? _envelope?.Currency : currency)
            : "—";

    private bool CanResetRange => SelectedReport.Filter switch
    {
        ReportFilter.Period => _from.Trim() != YearStart() || _to.Trim() != Today(),
        ReportFilter.AsOf => _asOf.Trim() != Today(),
        _ => false,
    };

    private IEnumerable<LegalEntity> OtherActiveEntities =>
        _entities.Where(entity => entity.Status == "active" && entity.Id != SelectedEntityId).Take(3);

    private void AddFieldError(string field, string message) => _fieldErrors[field] = message;

    private string? FieldError(string field) => _fieldErrors.GetValueOrDefault(field);

    private string? FieldAriaInvalid(string field) => _fieldErrors.ContainsKey(field) ? "true" : null;

    private string? FieldAriaDescribedBy(string field) => _fieldErrors.ContainsKey(field) ? $"report-{field}-error" : null;

    private static string Today() =>
        DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string YearStart() =>
        new DateOnly(DateTime.UtcNow.Year, 1, 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool TryDate(string raw, out DateOnly value) =>
        DateOnly.TryParse(raw.Trim(), CultureInfo.InvariantCulture, out value);
}
