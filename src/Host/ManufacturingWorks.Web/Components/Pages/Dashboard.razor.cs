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
    private int _items;
    private bool _showOperations;
    private Guid? _selectedEntityId;

    private static readonly EntityFacts EmptyFacts = new(0, null, [], 0, [], [], []);

    private static readonly (string Key, string Label)[] PipelineBuckets =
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

    private string ScopeLabel => SelectedScopeEntity?.Code ?? "All entities";

    private string ScopeCurrency => SelectedScopeEntity?.BaseCurrency ?? _tenant?.BaseCurrency ?? "";

    private int VisibleStockBalanceCount =>
        ScopedEntities.Sum(entity => FactsFor(entity).StockBalanceCount);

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
        _showOperations ? Money(VisibleOpenReceivables, ScopeCurrency) : "—";

    private string InventoryValueLabel =>
        _showOperations ? Money(VisibleInventoryValue, ScopeCurrency) : "—";

    private IReadOnlyList<PipelineRow> VisiblePipeline
    {
        get
        {
            var entities = ScopedEntities;
            var rows = new List<PipelineRow>();

            if (Session.HasPermission("sales.read"))
            {
                rows.Add(Pipeline(
                    "Sales orders",
                    PipelineHref("/sales/orders"),
                    entities.SelectMany(entity => FactsFor(entity).SalesOrderStatuses)));
            }

            if (Session.HasPermission("procurement.read"))
            {
                rows.Add(Pipeline(
                    "Purchase orders",
                    PipelineHref("/procurement/orders"),
                    entities.SelectMany(entity => FactsFor(entity).PurchaseOrderStatuses)));
            }

            if (Session.HasPermission("manufacturing.read"))
            {
                rows.Add(Pipeline(
                    "Production orders",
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
            _announcement = "Arrange mode enabled.";
            return;
        }

        _announcement = "Layout saved.";
        await SaveAppOrderAsync();
    }

    private async Task ResetAppOrderAsync()
    {
        _appOrder.Clear();
        EnsureAppOrder();
        _announcement = "Layout reset.";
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
        _announcement = $"{apps[index].Name} moved {(direction < 0 ? "earlier" : "later")} to position {PositionOf(key)}.";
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

        _announcement = $"{name} moved to position {PositionOf(dragged)}.";
        await SaveAppOrderAsync();
    }

    private async Task ToggleFavoriteAsync(string key)
    {
        EnsureAppOrder();
        var name = AppName(key);

        if (_favorites.Contains(key))
        {
            _favorites.Remove(key);
            _announcement = $"{name} unpinned from favorites.";
        }
        else
        {
            _favorites.Add(key);
            _announcement = $"{name} pinned to favorites.";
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
        PipelineBuckets.FirstOrDefault(entry => entry.Key == bucket).Label ?? "Other";

    private static IReadOnlyList<(string Key, string Label, int Count)> LegendFor(IReadOnlyList<PipelineRow> rows) =>
        rows
            .SelectMany(row => row.Segments)
            .GroupBy(segment => segment.Bucket)
            .Select(group => (Key: group.Key, Label: BucketLabel(group.Key), Count: group.Sum(segment => segment.Count)))
            .OrderBy(entry => Array.FindIndex(PipelineBuckets, bucket => bucket.Key == entry.Key))
            .ToArray();

    private static string PipelineAria(PipelineRow row) =>
        $"{row.Label}: {row.Total} live {(row.Total == 1 ? "document" : "documents")}" + (row.Segments.Count == 0
            ? ""
            : " — " + string.Join(", ", row.Segments.Select(segment => $"{segment.Label} {segment.Count}")));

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

    private void RecordOperationsProblem(int status, ApiProblem? problem)
    {
        if (status is 401 or 403 or 404)
        {
            return;
        }

        _problem ??= problem;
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

        var items = await Api.GetAllAsync<Item>("items");

        if (!items.Ok || items.Value is null)
        {
            _problem = items.Problem;
            _loading = false;
            return;
        }

        _items = items.Value.Count;

        var stockBalanceCounts = await LoadStockBalanceCountsAsync();

        if (stockBalanceCounts is null)
        {
            _loading = false;
            return;
        }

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

        if (_entities.Count > 0 && Session.HasPermission("reporting.view"))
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

    private async Task<Dictionary<Guid, int>?> LoadStockBalanceCountsAsync()
    {
        var results = await Task.WhenAll(_entities.Select(entity =>
            Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={entity.Id}")));
        var counts = new Dictionary<Guid, int>();

        for (var index = 0; index < _entities.Count; index++)
        {
            var result = results[index];

            if (!result.Ok || result.Value is null)
            {
                _problem = result.Problem;
                return null;
            }

            counts[_entities[index].Id] = result.Value.Count;
        }

        return counts;
    }

    private async Task LoadOperationsAsync()
    {
        var legalEntityIds = string.Join(",", _entities.Select(entity => entity.Id));
        var group = await Api.GetAsync<GroupSummaryReport>($"reports/group-summary?legalEntityIds={legalEntityIds}");

        if (!group.Ok || group.Value is null)
        {
            RecordOperationsProblem(group.Status, group.Problem);
            return;
        }

        var invoices = await Api.GetAsync<OutstandingInvoiceReport>(
            $"reports/outstanding-invoices?legalEntityIds={legalEntityIds}");

        if (!invoices.Ok || invoices.Value is null)
        {
            RecordOperationsProblem(invoices.Status, invoices.Problem);
            return;
        }

        var pendingInspections = new Dictionary<Guid, int>();

        if (Session.HasPermission("quality.read"))
        {
            var inspectionResults = await Task.WhenAll(_entities.Select(entity =>
                Api.GetAllAsync<Inspection>($"inspections?legalEntityId={entity.Id}")));

            for (var index = 0; index < _entities.Count; index++)
            {
                var result = inspectionResults[index];

                if (!result.Ok || result.Value is null)
                {
                    RecordOperationsProblem(result.Status, result.Problem);
                    return;
                }

                pendingInspections[_entities[index].Id] =
                    result.Value.Count(inspection => inspection.Status is "pending" or "in_progress");
            }
        }

        var emptyStatuses = Task.FromResult(new Dictionary<Guid, IReadOnlyList<string>>());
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
        var salesStatuses = await salesTask;
        var purchaseStatuses = await purchaseTask;
        var productionStatuses = await productionTask;

        var summaryRows = group.Value.Rows
            .GroupBy(row => row.LegalEntityId)
            .ToDictionary(grouping => grouping.Key, grouping => grouping.First());
        var invoiceRows = invoices.Value.Rows
            .GroupBy(row => row.LegalEntityId)
            .ToDictionary(grouping => grouping.Key, grouping => (IReadOnlyList<OutstandingInvoiceRow>)grouping.ToArray());

        foreach (var entity in _entities)
        {
            _entityFacts[entity.Id] = new EntityFacts(
                FactsFor(entity).StockBalanceCount,
                summaryRows.GetValueOrDefault(entity.Id),
                invoiceRows.GetValueOrDefault(entity.Id) ?? Array.Empty<OutstandingInvoiceRow>(),
                pendingInspections.GetValueOrDefault(entity.Id),
                salesStatuses.GetValueOrDefault(entity.Id) ?? Array.Empty<string>(),
                purchaseStatuses.GetValueOrDefault(entity.Id) ?? Array.Empty<string>(),
                productionStatuses.GetValueOrDefault(entity.Id) ?? Array.Empty<string>());
        }

        _showOperations = true;
    }

    private async Task<Dictionary<Guid, IReadOnlyList<string>>> LoadOrderStatusesAsync<T>(
        string resource,
        Func<T, string> statusSelector)
    {
        var results = await Task.WhenAll(_entities.Select(entity =>
            Api.GetAllAsync<T>($"{resource}?legalEntityId={entity.Id}")));
        var statuses = new Dictionary<Guid, IReadOnlyList<string>>();

        for (var index = 0; index < _entities.Count; index++)
        {
            var result = results[index];
            var entity = _entities[index];

            if (!result.Ok || result.Value is null)
            {
                RecordOperationsProblem(result.Status, result.Problem);
                statuses[entity.Id] = [];
            }
            else
            {
                statuses[entity.Id] = result.Value.Select(statusSelector).ToArray();
            }
        }

        return statuses;
    }
}
