using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages;

public partial class Dashboard
{
    private bool _loading = true;
    private readonly HashSet<string> _favorites = new(StringComparer.Ordinal);
    private readonly List<string> _appOrder = [];
    private readonly Dictionary<Guid, EntityFacts> _entityFacts = [];
    private bool _arranging;
    private string? _draggedAppKey;
    private string? _appDropKey;
    private string _announcement = "";
    private ApiProblem? _problem;
    private Tenant? _tenant;
    private List<LegalEntity> _entities = [];
    private int? _items;
    private bool _hasGroupSummary;
    private bool _hasOutstandingInvoices;
    private bool _showInspections;
    private bool _stockBalancesLoaded;
    private bool _salesPipelineLoaded;
    private bool _purchasePipelineLoaded;
    private bool _productionPipelineLoaded;
    private bool _showPipeline;
    private Guid? _selectedEntityId;

    private static readonly EntityFacts EmptyFacts = new(0, null, [], 0, [], [], []);

    private static readonly (string Key, string LabelKey)[] PipelineBuckets =
    [
        ("done", "Fulfilled"),
        ("active", "In progress"),
        ("attention", "Attention"),
        ("blocked", "Blocked"),
        ("draft", "Draft")
    ];

    private sealed record EntityFacts(
        int StockBalanceCount,
        GroupSummaryRow? Summary,
        IReadOnlyList<OutstandingInvoiceRow> OutstandingInvoices,
        int PendingInspections,
        IReadOnlyList<string> SalesOrderStatuses,
        IReadOnlyList<string> PurchaseOrderStatuses,
        IReadOnlyList<string> ProductionOrderStatuses);

    private sealed record PipelineRow(string Label, string Href, int Total, IReadOnlyList<PipelineSegment> Segments);

    private sealed record PipelineSegment(string Bucket, string Label, int Count);

    private sealed record CurrencyTotal(string Currency, decimal Amount);

    private IReadOnlyList<WorkspaceApp> VisibleApps => AppCatalog.VisibleFor(Session);

    private IReadOnlyList<WorkspaceApp> OrderedApps =>
        VisibleApps
            .Where(app => app.Key != "home")
            .OrderBy(app => _favorites.Contains(app.Key) ? 0 : 1)
            .ThenBy(app => _appOrder.IndexOf(app.Key) is var index && index >= 0 ? index : int.MaxValue)
            .ToList();

    private LegalEntity? SelectedScopeEntity =>
        _selectedEntityId is { } id
            ? _entities.FirstOrDefault(entity => entity.Id == id)
            : _entities.Count == 1 ? _entities[0] : null;

    private IReadOnlyList<LegalEntity> ScopedEntities =>
        SelectedScopeEntity is { } selected && _selectedEntityId is not null ? [selected] : _entities;

    private string ScopeLabel => SelectedScopeEntity?.Code ?? UiText.T("All entities");

    private string ScopeCurrency => SelectedScopeEntity?.BaseCurrency ?? _tenant?.BaseCurrency ?? "";

    private int VisibleStockBalanceCount =>
        ScopedEntities.Sum(entity => FactsFor(entity).StockBalanceCount);

    private string StockBalanceRowsLabel =>
        Session.HasPermission("inventory.stock.read") && _stockBalancesLoaded ? VisibleStockBalanceCount.ToString() : "—";

    private int VisiblePendingInspections =>
        ScopedEntities.Sum(entity => FactsFor(entity).PendingInspections);

    private IReadOnlyList<CurrencyTotal> VisibleInventoryValue =>
        SumByCurrency(
            ScopedEntities
                .Select(entity => FactsFor(entity).Summary)
                .OfType<GroupSummaryRow>()
                .Select(summary => (summary.InventoryValue.AmountValue, summary.InventoryValue.Currency)));

    private IReadOnlyList<CurrencyTotal> VisibleOpenReceivables =>
        SumByCurrency(
            ScopedEntities
                .SelectMany(entity => FactsFor(entity).OutstandingInvoices)
                .Select(row => (row.OpenAmount.AmountValue, row.OpenAmount.Currency)));

    private string OpenReceivablesLabel =>
        _hasOutstandingInvoices ? Money(VisibleOpenReceivables, ScopeCurrency) : "—";

    private string InventoryValueLabel =>
        _hasGroupSummary ? Money(VisibleInventoryValue, ScopeCurrency) : "—";

    private IReadOnlyList<PipelineRow> VisiblePipeline
    {
        get
        {
            var entities = ScopedEntities;
            var rows = new List<PipelineRow>();

            if (_salesPipelineLoaded)
            {
                rows.Add(Pipeline(
                    UiText.T("Sales orders"),
                    PipelineHref("/sales/orders"),
                    entities.SelectMany(entity => FactsFor(entity).SalesOrderStatuses)));
            }

            if (_purchasePipelineLoaded)
            {
                rows.Add(Pipeline(
                    UiText.T("Purchase orders"),
                    PipelineHref("/procurement/orders"),
                    entities.SelectMany(entity => FactsFor(entity).PurchaseOrderStatuses)));
            }

            if (_productionPipelineLoaded)
            {
                rows.Add(Pipeline(
                    UiText.T("Production orders"),
                    PipelineHref("/manufacturing/orders"),
                    entities.SelectMany(entity => FactsFor(entity).ProductionOrderStatuses)));
            }

            return rows;
        }
    }

    private EntityFacts FactsFor(LegalEntity entity) =>
        _entityFacts.TryGetValue(entity.Id, out var facts) ? facts : EmptyFacts;

    private string PipelineHref(string path) =>
        _selectedEntityId is { } entityId ? $"{path}?entity={entityId}" : path;

    private string ScopeHref(string path) =>
        _selectedEntityId is { } entityId ? $"{path}?entity={entityId}" : path;

    private void ScopeChanged() => Scope.Remember(_selectedEntityId);

    private string AppHref(WorkspaceApp app) =>
        _selectedEntityId is not null
        && app.Key is "flow" or "inventory" or "procurement" or "manufacturing" or "sales" or "accounting" or "quality"
            ? ScopeHref(app.Href)
            : app.Href;

    private void EnsureAppOrder()
    {
        foreach (var app in VisibleApps.Where(app => app.Key != "home"))
        {
            if (!_appOrder.Contains(app.Key, StringComparer.Ordinal))
            {
                _appOrder.Add(app.Key);
            }
        }
    }

    private string AppName(string key) =>
        VisibleApps.FirstOrDefault(app => string.Equals(app.Key, key, StringComparison.Ordinal))?.Name ?? key;

    private int PositionOf(string key)
    {
        var apps = OrderedApps.ToArray();
        return Array.FindIndex(apps, app => string.Equals(app.Key, key, StringComparison.Ordinal)) + 1;
    }

    private async Task ToggleArrangeAsync()
    {
        _arranging = !_arranging;
        _draggedAppKey = null;
        _appDropKey = null;

        if (_arranging)
        {
            EnsureAppOrder();
            _announcement = UiText.T("Arrange mode enabled.");
            return;
        }

        _announcement = UiText.T("Layout saved.");
        await SaveAppOrderAsync();
    }

    private async Task ResetAppOrderAsync()
    {
        _appOrder.Clear();
        EnsureAppOrder();
        _announcement = UiText.T("Layout reset.");
        await SaveAppOrderAsync();
    }

    private void StartAppDrag(string key)
    {
        if (_arranging)
        {
            _draggedAppKey = key;
            _appDropKey = null;
        }
    }

    private void EndAppDrag()
    {
        _draggedAppKey = null;
        _appDropKey = null;
    }

    private void EnterAppTile(string key)
    {
        if (_arranging && _draggedAppKey is not null && !string.Equals(_draggedAppKey, key, StringComparison.Ordinal))
        {
            _appDropKey = key;
        }
    }

    private void LeaveAppTile(string key)
    {
        if (string.Equals(_appDropKey, key, StringComparison.Ordinal))
        {
            _appDropKey = null;
        }
    }

    private string AppTileWrapClass(string key)
    {
        if (!_arranging)
        {
            return "";
        }

        if (_draggedAppKey is not null)
        {
            if (string.Equals(_draggedAppKey, key, StringComparison.Ordinal))
            {
                return "cursor-grab opacity-40";
            }

            if (_favorites.Contains(_draggedAppKey) != _favorites.Contains(key))
            {
                return "cursor-grab opacity-55";
            }
        }

        return "cursor-grab";
    }

    private string AppTileStateClass(string key)
    {
        if (_draggedAppKey is null)
        {
            return "border-dashed border-line";
        }

        if (string.Equals(_draggedAppKey, key, StringComparison.Ordinal))
        {
            return "border-dashed border-line-strong";
        }

        if (_favorites.Contains(_draggedAppKey) != _favorites.Contains(key))
        {
            return "border-solid border-transparent";
        }

        return string.Equals(_appDropKey, key, StringComparison.Ordinal)
            ? "border-solid border-accent ring-2 ring-accent-soft"
            : "border-solid border-transparent";
    }

    private void TileClicked()
    {
        if (_arranging)
        {
            EndAppDrag();
        }
    }

    private bool CanMove(string key, int direction)
    {
        if (!_arranging)
        {
            return false;
        }

        var apps = OrderedApps.ToArray();
        var index = Array.FindIndex(apps, app => string.Equals(app.Key, key, StringComparison.Ordinal));
        var neighborIndex = index + direction;

        return index >= 0
            && neighborIndex >= 0
            && neighborIndex < apps.Length
            && _favorites.Contains(key) == _favorites.Contains(apps[neighborIndex].Key);
    }

    private async Task MoveAppAsync(string key, int direction)
    {
        if (!_arranging)
        {
            return;
        }

        EnsureAppOrder();
        var apps = OrderedApps.ToArray();
        var index = Array.FindIndex(apps, app => string.Equals(app.Key, key, StringComparison.Ordinal));
        var neighborIndex = index + direction;

        if (index < 0 || neighborIndex < 0 || neighborIndex >= apps.Length)
        {
            return;
        }

        var neighbor = apps[neighborIndex];

        if (_favorites.Contains(key) != _favorites.Contains(neighbor.Key))
        {
            return;
        }

        var keyIndex = _appOrder.IndexOf(key);
        var neighborKeyIndex = _appOrder.IndexOf(neighbor.Key);

        if (keyIndex < 0 || neighborKeyIndex < 0)
        {
            return;
        }

        (_appOrder[keyIndex], _appOrder[neighborKeyIndex]) = (_appOrder[neighborKeyIndex], _appOrder[keyIndex]);
        var position = PositionOf(key);
        _announcement = direction < 0
            ? UiText.T("{0} moved earlier to position {1}.", apps[index].Name, position)
            : UiText.T("{0} moved later to position {1}.", apps[index].Name, position);
        await SaveAppOrderAsync();
    }

    private async Task DropOnAppAsync(string targetKey)
    {
        if (!_arranging || _draggedAppKey is not { } dragged || string.Equals(dragged, targetKey, StringComparison.Ordinal))
        {
            EndAppDrag();
            return;
        }

        var moved = false;

        if (_favorites.Contains(dragged) == _favorites.Contains(targetKey))
        {
            _appOrder.Remove(dragged);
            var targetIndex = _appOrder.IndexOf(targetKey);
            _appOrder.Insert(targetIndex < 0 ? _appOrder.Count : targetIndex, dragged);
            moved = true;
        }

        var name = AppName(dragged);
        EndAppDrag();

        if (!moved)
        {
            return;
        }

        _announcement = UiText.T("{0} moved to position {1}.", name, PositionOf(dragged));
        await SaveAppOrderAsync();
    }

    private async Task ToggleFavoriteAsync(string key)
    {
        EnsureAppOrder();
        var name = AppName(key);

        if (_favorites.Contains(key))
        {
            _favorites.Remove(key);
            _announcement = UiText.T("{0} unpinned from favorites.", name);
        }
        else
        {
            _favorites.Add(key);
            _announcement = UiText.T("{0} pinned to favorites.", name);
        }

        await CircuitClosed.IgnoreAsync(
            () => JS.InvokeVoidAsync("mwShell.saveFavorites", new object[] { _favorites.ToArray() }).AsTask());
    }

    private async Task SaveAppOrderAsync()
    {
        await CircuitClosed.IgnoreAsync(
            () => JS.InvokeVoidAsync("mwShell.saveAppOrder", new object[] { _appOrder.ToArray() }).AsTask());
    }

    private static PipelineRow Pipeline(string label, string href, IEnumerable<string> statuses)
    {
        var live = statuses
            .Where(status => status is not "closed" and not "cancelled" and not "rejected")
            .ToArray();

        var segments = live
            .GroupBy(BucketOf)
            .Select(group => new PipelineSegment(group.Key, BucketLabel(group.Key), group.Count()))
            .OrderBy(segment => Array.FindIndex(PipelineBuckets, bucket => bucket.Key == segment.Bucket))
            .ToArray();

        return new PipelineRow(label, href, live.Length, segments);
    }

    private static string BucketOf(string status) => Display.BadgeTone(status) switch
    {
        "ok" => "done",
        "info" => "active",
        "warn" => "attention",
        "danger" => "blocked",
        _ => "draft"
    };

    private static string ToneOf(string bucket) => bucket switch
    {
        "done" => "ok",
        "active" => "accent",
        "attention" => "warn",
        "blocked" => "danger",
        _ => "muted"
    };

    private static string BucketLabel(string bucket) =>
        UiText.T(PipelineBuckets.FirstOrDefault(entry => entry.Key == bucket).LabelKey ?? "Other");

    private static IReadOnlyList<(string Key, string Label, int Count)> LegendFor(IReadOnlyList<PipelineRow> rows) =>
        rows
            .SelectMany(row => row.Segments)
            .GroupBy(segment => segment.Bucket)
            .Select(group => (Key: group.Key, Label: BucketLabel(group.Key), Count: group.Sum(segment => segment.Count)))
            .OrderBy(entry => Array.FindIndex(PipelineBuckets, bucket => bucket.Key == entry.Key))
            .ToArray();

    private static string PipelineAria(PipelineRow row)
    {
        var summary = row.Total == 1
            ? UiText.T("{0}: {1} live document", row.Label, row.Total)
            : UiText.T("{0}: {1} live documents", row.Label, row.Total);

        return row.Segments.Count == 0
            ? summary
            : UiText.T("{0}. {1}", summary, string.Join(", ", row.Segments.Select(segment => $"{segment.Label} {segment.Count}")));
    }

    private static IReadOnlyList<CurrencyTotal> SumByCurrency(IEnumerable<(decimal Amount, string Currency)> values) =>
        values
            .GroupBy(x => x.Currency, StringComparer.OrdinalIgnoreCase)
            .Select(group => new CurrencyTotal(group.Key, group.Sum(x => x.Amount)))
            .OrderBy(x => x.Currency, StringComparer.Ordinal)
            .ToList();

    private static string Money(IReadOnlyList<CurrencyTotal> values, string? baseCurrency)
    {
        if (values.Count == 0)
        {
            return string.IsNullOrWhiteSpace(baseCurrency) ? "—" : Display.Money(0m, baseCurrency);
        }

        var nonZero = values.Where(value => value.Amount != 0m).ToArray();

        if (nonZero.Length == 0)
        {
            return Display.Money(0m, string.IsNullOrWhiteSpace(baseCurrency) ? values[0].Currency : baseCurrency);
        }

        return string.Join(" · ", nonZero.Select(value => Display.Money(value.Amount, value.Currency)));
    }

    private void RecordOperationsProblem(ApiProblem? problem)
    {
        if (problem is not null)
        {
            _problem ??= problem;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        var tenants = await Api.GetAllAsync<Tenant>("tenants");

        if (!tenants.Ok || tenants.Value is null)
        {
            _problem = tenants.Problem;
            _loading = false;
            return;
        }

        _tenant = tenants.Value.FirstOrDefault(x => x.Id == Session.TenantId);

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _problem = entities.Problem;
            _loading = false;
            return;
        }

        _entities = entities.Value
            .OrderBy(entity => entity.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entity => entity.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (Session.HasPermission("masterdata.item.read"))
        {
            var items = await Api.GetAllAsync<Item>("items");

            _items = items.Ok && items.Value is not null
                ? items.Value.Count(item => item.IsActive)
                : null;

            if (!items.Ok || items.Value is null)
            {
                RecordOperationsProblem(items.Problem);
            }
        }

        var stockBalanceCounts = await LoadStockBalanceCountsAsync();

        foreach (var entity in _entities)
        {
            _entityFacts[entity.Id] = new EntityFacts(
                stockBalanceCounts.GetValueOrDefault(entity.Id),
                null,
                [],
                0,
                [],
                [],
                []);
        }

        if (_entities.Count > 0)
        {
            await LoadOperationsAsync();
        }

        _loading = false;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || !Session.IsAuthenticated)
        {
            return;
        }

        await CircuitClosed.IgnoreAsync(async () =>
        {
            var favorites = await JS.InvokeAsync<string[]>("mwShell.favoriteApps");

            if (favorites is not null)
            {
                foreach (var key in favorites)
                {
                    _favorites.Add(key);
                }
            }

            var order = await JS.InvokeAsync<string[]>("mwShell.appOrder");

            if (order is not null)
            {
                _appOrder.AddRange(order.Where(key => !string.IsNullOrWhiteSpace(key)));
            }

            EnsureAppOrder();
            StateHasChanged();
        });
    }

    private async Task<Dictionary<Guid, int>> LoadStockBalanceCountsAsync()
    {
        var counts = _entities.ToDictionary(entity => entity.Id, _ => 0);
        _stockBalancesLoaded = Session.HasPermission("inventory.stock.read");

        if (!_stockBalancesLoaded)
        {
            return counts;
        }

        var results = await Task.WhenAll(_entities.Select(entity =>
            Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={entity.Id}")));

        for (var index = 0; index < _entities.Count; index++)
        {
            var result = results[index];

            if (!result.Ok || result.Value is null)
            {
                RecordOperationsProblem(result.Problem);
                _stockBalancesLoaded = false;
                counts[_entities[index].Id] = 0;
                continue;
            }

            counts[_entities[index].Id] = result.Value.Count(row => row.Quantity.Amount != 0);
        }

        return counts;
    }

    private async Task LoadOperationsAsync()
    {
        var legalEntityIds = string.Join(",", _entities.Select(entity => entity.Id));
        GroupSummaryReport? group = null;
        OutstandingInvoiceReport? invoices = null;

        if (Session.HasPermission("reporting.view"))
        {
            var groupResult = await Api.GetAsync<GroupSummaryReport>($"reports/group-summary?legalEntityIds={legalEntityIds}");

            if (groupResult.Ok && groupResult.Value is not null)
            {
                group = groupResult.Value;
            }
            else
            {
                RecordOperationsProblem(groupResult.Problem);
            }

            var invoiceResult = await Api.GetAsync<OutstandingInvoiceReport>(
                $"reports/outstanding-invoices?legalEntityIds={legalEntityIds}");

            if (invoiceResult.Ok && invoiceResult.Value is not null)
            {
                invoices = invoiceResult.Value;
            }
            else
            {
                RecordOperationsProblem(invoiceResult.Problem);
            }
        }

        var pendingInspections = new Dictionary<Guid, int>();
        var inspectionsLoaded = true;

        if (Session.HasPermission("quality.read"))
        {
            var inspectionResults = await Task.WhenAll(_entities.Select(entity =>
                Api.GetAllAsync<Inspection>($"inspections?legalEntityId={entity.Id}")));

            for (var index = 0; index < _entities.Count; index++)
            {
                var result = inspectionResults[index];

                if (!result.Ok || result.Value is null)
                {
                    RecordOperationsProblem(result.Problem);
                    inspectionsLoaded = false;
                    continue;
                }

                pendingInspections[_entities[index].Id] =
                    result.Value.Count(inspection => inspection.Status is "pending" or "in_progress");
            }
        }
        else
        {
            inspectionsLoaded = false;
        }

        var emptyStatuses = Task.FromResult((
            Statuses: new Dictionary<Guid, IReadOnlyList<string>>(),
            Ok: true));
        var salesTask = Session.HasPermission("sales.read")
            ? LoadOrderStatusesAsync<SalesOrder>("sales-orders", order => order.Status)
            : emptyStatuses;
        var purchaseTask = Session.HasPermission("procurement.read")
            ? LoadOrderStatusesAsync<PurchaseOrder>("purchase-orders", order => order.Status)
            : emptyStatuses;
        var productionTask = Session.HasPermission("manufacturing.read")
            ? LoadOrderStatusesAsync<ProductionOrder>("production-orders", order => order.Status)
            : emptyStatuses;

        await Task.WhenAll(salesTask, purchaseTask, productionTask);
        var sales = await salesTask;
        var purchase = await purchaseTask;
        var production = await productionTask;

        _hasGroupSummary = group is not null;
        _hasOutstandingInvoices = invoices is not null;
        _showInspections = inspectionsLoaded;
        _salesPipelineLoaded = Session.HasPermission("sales.read") && sales.Ok;
        _purchasePipelineLoaded = Session.HasPermission("procurement.read") && purchase.Ok;
        _productionPipelineLoaded = Session.HasPermission("manufacturing.read") && production.Ok;
        _showPipeline = _salesPipelineLoaded || _purchasePipelineLoaded || _productionPipelineLoaded;

        var summaryRows = group?.Rows
            .GroupBy(row => row.LegalEntityId)
            .ToDictionary(grouping => grouping.Key, grouping => grouping.First())
            ?? [];
        var invoiceRows = invoices?.Rows
            .GroupBy(row => row.LegalEntityId)
            .ToDictionary(grouping => grouping.Key, grouping => (IReadOnlyList<OutstandingInvoiceRow>)grouping.ToArray())
            ?? [];

        foreach (var entity in _entities)
        {
            _entityFacts[entity.Id] = new EntityFacts(
                FactsFor(entity).StockBalanceCount,
                summaryRows.GetValueOrDefault(entity.Id),
                invoiceRows.GetValueOrDefault(entity.Id) ?? Array.Empty<OutstandingInvoiceRow>(),
                pendingInspections.GetValueOrDefault(entity.Id),
                sales.Statuses.GetValueOrDefault(entity.Id) ?? Array.Empty<string>(),
                purchase.Statuses.GetValueOrDefault(entity.Id) ?? Array.Empty<string>(),
                production.Statuses.GetValueOrDefault(entity.Id) ?? Array.Empty<string>());
        }
    }

    private async Task<(Dictionary<Guid, IReadOnlyList<string>> Statuses, bool Ok)> LoadOrderStatusesAsync<T>(
        string resource,
        Func<T, string> statusSelector)
    {
        var results = await Task.WhenAll(_entities.Select(entity =>
            Api.GetAllAsync<T>($"{resource}?legalEntityId={entity.Id}")));
        var statuses = new Dictionary<Guid, IReadOnlyList<string>>();
        var allOk = true;

        for (var index = 0; index < _entities.Count; index++)
        {
            var result = results[index];
            var entity = _entities[index];

            if (!result.Ok || result.Value is null)
            {
                RecordOperationsProblem(result.Problem);
                allOk = false;
                statuses[entity.Id] = [];
            }
            else
            {
                statuses[entity.Id] = result.Value.Select(statusSelector).ToArray();
            }
        }

        return (statuses, allOk);
    }
}
