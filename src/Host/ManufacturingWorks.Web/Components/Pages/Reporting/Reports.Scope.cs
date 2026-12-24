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
}
