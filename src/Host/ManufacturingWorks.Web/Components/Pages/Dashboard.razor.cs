using ManufacturingWorks.Web.Services;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages;

public partial class Dashboard
{
    private static readonly IReadOnlyDictionary<string, int> NoStatuses =
        new Dictionary<string, int>(StringComparer.Ordinal);

    private static readonly EntityFacts EmptyFacts = new(0, null, [], 0, NoStatuses, NoStatuses, NoStatuses);

    private static readonly (string Key, string LabelKey)[] PipelineBuckets =
    [
        ("done", "Fulfilled"),
        ("active", "In progress"),
        ("attention", "Attention"),
        ("blocked", "Blocked"),
        ("draft", "Draft")
    ];

    private readonly List<string> _appOrder = [];
    private readonly Dictionary<Guid, EntityFacts> _entityFacts = [];
    private readonly HashSet<string> _favorites = new(StringComparer.Ordinal);
    private string _announcement = "";
    private string? _appDropKey;
    private bool _arranging;
    private string? _draggedAppKey;
    private List<LegalEntity> _entities = [];
    private bool _hasGroupSummary;
    private bool _hasOutstandingInvoices;
    private int? _items;
    private bool _loading = true;
    private ApiProblem? _problem;
    private bool _productionPipelineLoaded;
    private bool _purchasePipelineLoaded;
    private bool _salesPipelineLoaded;
    private Guid? _selectedEntityId;
    private bool _showInspections;
    private bool _showPipeline;
    private bool _stockBalancesLoaded;
    private Tenant? _tenant;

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
            : _entities.Count == 1
                ? _entities[0]
                : null;

    private IReadOnlyList<LegalEntity> ScopedEntities =>
        SelectedScopeEntity is { } selected && _selectedEntityId is not null ? [selected] : _entities;

    private string ScopeLabel => SelectedScopeEntity?.Code ?? UiText.T("All entities");

    private string ScopeCurrency => SelectedScopeEntity?.BaseCurrency ?? _tenant?.BaseCurrency ?? "";

    private int VisibleStockBalanceCount =>
        ScopedEntities.Sum(entity => FactsFor(entity).StockBalanceCount);

    private string StockBalanceRowsLabel =>
        Session.HasPermission("inventory.stock.read") && _stockBalancesLoaded
            ? VisibleStockBalanceCount.ToString()
            : "—";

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
            var facts = new List<EntityFacts>();

            foreach (var entity in ScopedEntities) facts.Add(FactsFor(entity));

            var rows = new List<PipelineRow>(3);

            if (_salesPipelineLoaded)
                rows.Add(Pipeline(
                    UiText.T("Sales orders"),
                    PipelineHref("/sales/orders"),
                    facts.Select(entity => entity.SalesOrdersByStatus)));

            if (_purchasePipelineLoaded)
                rows.Add(Pipeline(
                    UiText.T("Purchase orders"),
                    PipelineHref("/procurement/orders"),
                    facts.Select(entity => entity.PurchaseOrdersByStatus)));

            if (_productionPipelineLoaded)
                rows.Add(Pipeline(
                    UiText.T("Production orders"),
                    PipelineHref("/manufacturing/orders"),
                    facts.Select(entity => entity.ProductionOrdersByStatus)));

            return rows;
        }
    }

    private EntityFacts FactsFor(LegalEntity entity)
    {
        return _entityFacts.TryGetValue(entity.Id, out var facts) ? facts : EmptyFacts;
    }

    private string PipelineHref(string path)
    {
        return _selectedEntityId is { } entityId ? $"{path}?entity={entityId}" : path;
    }

    private string ScopeHref(string path)
    {
        return _selectedEntityId is { } entityId ? $"{path}?entity={entityId}" : path;
    }

    private void ScopeChanged()
    {
        Scope.Remember(_selectedEntityId);
    }

    private string AppHref(WorkspaceApp app)
    {
        return _selectedEntityId is not null
               && app.Key is "flow" or "inventory" or "procurement" or "manufacturing" or "sales" or "accounting"
                   or "quality"
            ? ScopeHref(app.Href)
            : app.Href;
    }

    private void EnsureAppOrder()
    {
        foreach (var app in VisibleApps.Where(app => app.Key != "home"))
            if (!_appOrder.Contains(app.Key, StringComparer.Ordinal))
                _appOrder.Add(app.Key);
    }

    private string AppName(string key)
    {
        return VisibleApps.FirstOrDefault(app => string.Equals(app.Key, key, StringComparison.Ordinal))?.Name ?? key;
    }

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
            _appDropKey = key;
    }

    private void LeaveAppTile(string key)
    {
        if (string.Equals(_appDropKey, key, StringComparison.Ordinal)) _appDropKey = null;
    }

    private string AppTileWrapClass(string key)
    {
        if (!_arranging) return "";

        if (_draggedAppKey is not null)
        {
            if (string.Equals(_draggedAppKey, key, StringComparison.Ordinal)) return "cursor-grab opacity-40";

            if (_favorites.Contains(_draggedAppKey) != _favorites.Contains(key)) return "cursor-grab opacity-55";
        }

        return "cursor-grab";
    }

    private string AppTileStateClass(string key)
    {
        if (_draggedAppKey is null) return "border-dashed border-line";

        if (string.Equals(_draggedAppKey, key, StringComparison.Ordinal)) return "border-dashed border-line-strong";

        if (_favorites.Contains(_draggedAppKey) != _favorites.Contains(key)) return "border-solid border-transparent";

        return string.Equals(_appDropKey, key, StringComparison.Ordinal)
            ? "border-solid border-accent ring-2 ring-accent-soft"
            : "border-solid border-transparent";
    }

    private void TileClicked()
    {
        if (_arranging) EndAppDrag();
    }

    private bool CanMove(string key, int direction)
    {
        if (!_arranging) return false;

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
        if (!_arranging) return;

        EnsureAppOrder();
        var apps = OrderedApps.ToArray();
        var index = Array.FindIndex(apps, app => string.Equals(app.Key, key, StringComparison.Ordinal));
        var neighborIndex = index + direction;

        if (index < 0 || neighborIndex < 0 || neighborIndex >= apps.Length) return;

        var neighbor = apps[neighborIndex];

        if (_favorites.Contains(key) != _favorites.Contains(neighbor.Key)) return;

        var keyIndex = _appOrder.IndexOf(key);
        var neighborKeyIndex = _appOrder.IndexOf(neighbor.Key);

        if (keyIndex < 0 || neighborKeyIndex < 0) return;

        (_appOrder[keyIndex], _appOrder[neighborKeyIndex]) = (_appOrder[neighborKeyIndex], _appOrder[keyIndex]);
        var position = PositionOf(key);
        _announcement = direction < 0
            ? UiText.T("{0} moved earlier to position {1}.", apps[index].Name, position)
            : UiText.T("{0} moved later to position {1}.", apps[index].Name, position);
        await SaveAppOrderAsync();
    }

    private async Task DropOnAppAsync(string targetKey)
    {
        if (!_arranging || _draggedAppKey is not { } dragged ||
            string.Equals(dragged, targetKey, StringComparison.Ordinal))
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

        if (!moved) return;

        _announcement = UiText.T("{0} moved to position {1}.", name, PositionOf(dragged));
        await SaveAppOrderAsync();
    }

    private async Task ToggleFavoriteAsync(string key)
    {
        EnsureAppOrder();
        var name = AppName(key);

        if (_favorites.Remove(key))
        {
            _announcement = UiText.T("{0} unpinned from favorites.", name);
        }
        else
        {
            _favorites.Add(key);
            _announcement = UiText.T("{0} pinned to favorites.", name);
        }

        await CircuitClosed.IgnoreAsync(() =>
            Js.InvokeVoidAsync("mwShell.saveFavorites", new object[] { _favorites.ToArray() }).AsTask());
    }

    private async Task SaveAppOrderAsync()
    {
        await CircuitClosed.IgnoreAsync(() =>
            Js.InvokeVoidAsync("mwShell.saveAppOrder", new object[] { _appOrder.ToArray() }).AsTask());
    }

    private static PipelineRow Pipeline(
        string label,
        string href,
        IEnumerable<IReadOnlyDictionary<string, int>> statusCounts)
    {
        var live = 0;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var statuses in statusCounts)
            foreach (var (status, count) in statuses)
            {
                if (status is "closed" or "cancelled" or "rejected" || count <= 0) continue;

                live += count;
                var bucket = BucketOf(status);
                counts[bucket] = counts.GetValueOrDefault(bucket) + count;
            }

        var segments = new List<PipelineSegment>(PipelineBuckets.Length);

        foreach (var bucket in PipelineBuckets)
        {
            if (counts.TryGetValue(bucket.Key, out var count))
                segments.Add(new PipelineSegment(bucket.Key, BucketLabel(bucket.Key), count));
        }

        return new PipelineRow(label, href, live, segments);
    }

    private static string BucketOf(string status)
    {
        return Display.BadgeTone(status) switch
        {
            "ok" => "done",
            "info" => "active",
            "warn" => "attention",
            "danger" => "blocked",
            _ => "draft"
        };
    }

    private static string ToneOf(string bucket)
    {
        return bucket switch
        {
            "done" => "ok",
            "active" => "accent",
            "attention" => "warn",
            "blocked" => "danger",
            _ => "muted"
        };
    }

    private static string BucketLabel(string bucket)
    {
        return UiText.T(PipelineBuckets.FirstOrDefault(entry => entry.Key == bucket).LabelKey ?? "Other");
    }

    private static IReadOnlyList<(string Key, string Label, int Count)> LegendFor(IReadOnlyList<PipelineRow> rows)
    {
        return rows
            .SelectMany(row => row.Segments)
            .GroupBy(segment => segment.Bucket)
            .Select(group =>
                (Key: group.Key, Label: BucketLabel(group.Key), Count: group.Sum(segment => segment.Count)))
            .OrderBy(entry => Array.FindIndex(PipelineBuckets, bucket => bucket.Key == entry.Key))
            .ToArray();
    }

    private static string PipelineAria(PipelineRow row)
    {
        var summary = row.Total == 1
            ? UiText.T("{0}: {1} live document", row.Label, row.Total)
            : UiText.T("{0}: {1} live documents", row.Label, row.Total);

        return row.Segments.Count == 0
            ? summary
            : UiText.T("{0}. {1}", summary,
                string.Join(", ", row.Segments.Select(segment => $"{segment.Label} {segment.Count}")));
    }

    private static IReadOnlyList<CurrencyTotal> SumByCurrency(IEnumerable<(decimal Amount, string Currency)> values)
    {
        return values
            .GroupBy(x => x.Currency, StringComparer.OrdinalIgnoreCase)
            .Select(group => new CurrencyTotal(group.Key, group.Sum(x => x.Amount)))
            .OrderBy(x => x.Currency, StringComparer.Ordinal)
            .ToList();
    }

    private static string Money(IReadOnlyList<CurrencyTotal> values, string? baseCurrency)
    {
        if (values.Count == 0) return string.IsNullOrWhiteSpace(baseCurrency) ? "—" : Display.Money(0m, baseCurrency);

        var nonZero = values.Where(value => value.Amount != 0m).ToArray();

        if (nonZero.Length == 0)
            return Display.Money(0m, string.IsNullOrWhiteSpace(baseCurrency) ? values[0].Currency : baseCurrency);

        return string.Join(" · ", nonZero.Select(value => Display.Money(value.Amount, value.Currency)));
    }

    private void RecordOperationsProblem(ApiProblem? problem)
    {
        if (problem is not null) _problem ??= problem;
    }

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated) return;

        var tenantsTask = Api.GetAllAsync<Tenant>("tenants");
        var entitiesTask = Api.GetAllAsync<LegalEntity>("legal-entities");
        Task<ApiResponse<List<Item>>>? itemsTask = Session.HasPermission("masterdata.item.read")
            ? Api.GetAllAsync<Item>("items")
            : null;
        var pending = new List<Task> { tenantsTask, entitiesTask };

        if (itemsTask is not null) pending.Add(itemsTask);

        await Task.WhenAll(pending);

        var tenants = await tenantsTask;

        if (!tenants.Ok || tenants.Value is null)
        {
            _problem = tenants.Problem;
            _loading = false;
            return;
        }

        _tenant = tenants.Value.FirstOrDefault(x => x.Id == Session.TenantId);

        var entities = await entitiesTask;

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

        if (itemsTask is not null)
        {
            var items = await itemsTask;

            _items = items.Ok && items.Value is not null
                ? items.Value.Count(item => item.IsActive)
                : null;

            if (!items.Ok || items.Value is null) RecordOperationsProblem(items.Problem);
        }

        await LoadOperationsAsync();

        _loading = false;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || !Session.IsAuthenticated) return;

        await CircuitClosed.IgnoreAsync(async () =>
        {
            var favorites = await Js.InvokeAsync<string[]>("mwShell.favoriteApps");

            if (favorites is not null)
                foreach (var key in favorites)
                    _favorites.Add(key);

            var order = await Js.InvokeAsync<string[]>("mwShell.appOrder");

            if (order is not null) _appOrder.AddRange(order.Where(key => !string.IsNullOrWhiteSpace(key)));

            EnsureAppOrder();
            StateHasChanged();
        });
    }

    private async Task<Dictionary<Guid, int>> LoadStockBalanceCountsAsync()
    {
        _stockBalancesLoaded = Session.HasPermission("inventory.stock.read");

        if (!_stockBalancesLoaded)
            return _entities.ToDictionary(entity => entity.Id, _ => 0);

        var results = await Task.WhenAll(_entities.Select(entity =>
            Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={entity.Id}")));
        var counts = new Dictionary<Guid, int>(_entities.Count);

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
        var canReadStock = Session.HasPermission("inventory.stock.read");
        var canViewReports = Session.HasPermission("reporting.view");
        var canReadWorkspaceSummary = canViewReports || Session.HasPermission("reporting.read");
        var canReadInspections = Session.HasPermission("quality.read");
        var canReadSales = Session.HasPermission("sales.read");
        var canReadPurchase = Session.HasPermission("procurement.read");
        var canReadProduction = Session.HasPermission("manufacturing.read");

        if (_entities.Count == 0)
        {
            _stockBalancesLoaded = canReadStock;
            return;
        }

        var legalEntityIds = string.Join(",", _entities.Select(entity => entity.Id));
        var workspaceTask = canReadWorkspaceSummary
            ? Api.GetAsync<WorkspaceSummaryReport>($"reports/workspace-summary?legalEntityIds={legalEntityIds}")
            : null;
        var groupTask = canViewReports
            ? Api.GetAsync<GroupSummaryReport>($"reports/group-summary?legalEntityIds={legalEntityIds}")
            : null;
        var invoiceTask = canViewReports
            ? Api.GetAsync<OutstandingInvoiceReport>($"reports/outstanding-invoices?legalEntityIds={legalEntityIds}")
            : null;
        var reportTasks = new List<Task>();

        if (workspaceTask is not null) reportTasks.Add(workspaceTask);
        if (groupTask is not null) reportTasks.Add(groupTask);
        if (invoiceTask is not null) reportTasks.Add(invoiceTask);

        await Task.WhenAll(reportTasks);

        WorkspaceSummaryReport? workspace = null;

        if (workspaceTask is not null)
        {
            var workspaceResult = await workspaceTask;

            if (workspaceResult.Ok && workspaceResult.Value is not null)
                workspace = workspaceResult.Value;
        }

        GroupSummaryReport? group = null;
        OutstandingInvoiceReport? invoices = null;

        if (groupTask is not null)
        {
            var groupResult = await groupTask;

            if (groupResult.Ok && groupResult.Value is not null)
                group = groupResult.Value;
            else
                RecordOperationsProblem(groupResult.Problem);
        }

        if (invoiceTask is not null)
        {
            var invoiceResult = await invoiceTask;

            if (invoiceResult.Ok && invoiceResult.Value is not null)
                invoices = invoiceResult.Value;
            else
                RecordOperationsProblem(invoiceResult.Problem);
        }

        Dictionary<Guid, int> stockBalanceCounts;
        var pendingInspections = new Dictionary<Guid, int>();
        var inspectionsLoaded = false;
        StatusLoad? sales = null;
        StatusLoad? purchase = null;
        StatusLoad? production = null;

        if (workspace is not null)
        {
            var workspaceRows = new Dictionary<Guid, WorkspaceEntitySummaryRow>();

            foreach (var row in workspace.Rows) workspaceRows.TryAdd(row.LegalEntityId, row);

            stockBalanceCounts = new Dictionary<Guid, int>(_entities.Count);

            foreach (var entity in _entities)
            {
                var count = 0;

                if (canReadStock && workspaceRows.TryGetValue(entity.Id, out var row))
                    count = row.StockBalanceCount;

                stockBalanceCounts[entity.Id] = count;
            }

            if (canReadInspections)
            {
                foreach (var entity in _entities)
                    pendingInspections[entity.Id] = workspaceRows.TryGetValue(entity.Id, out var row)
                        ? row.PendingInspectionsCount
                        : 0;

                inspectionsLoaded = true;
            }

            _stockBalancesLoaded = canReadStock;
            sales = canReadSales
                ? WorkspaceStatusLoad(workspaceRows, row => row.SalesOrdersByStatus)
                : null;
            purchase = canReadPurchase
                ? WorkspaceStatusLoad(workspaceRows, row => row.PurchaseOrdersByStatus)
                : null;
            production = canReadProduction
                ? WorkspaceStatusLoad(workspaceRows, row => row.ProductionOrdersByStatus)
                : null;
        }
        else
        {
            var stockBalanceCountsTask = LoadStockBalanceCountsAsync();
            var inspectionTask = canReadInspections
                ? Task.WhenAll(_entities.Select(entity =>
                    Api.GetAllAsync<Inspection>($"inspections?legalEntityId={entity.Id}")))
                : null;
            Task<StatusLoad>? salesTask = canReadSales
                ? LoadOrderStatusesAsync<SalesOrder>("sales-orders", order => order.Status)
                : null;
            Task<StatusLoad>? purchaseTask = canReadPurchase
                ? LoadOrderStatusesAsync<PurchaseOrder>("purchase-orders", order => order.Status)
                : null;
            Task<StatusLoad>? productionTask = canReadProduction
                ? LoadOrderStatusesAsync<ProductionOrder>("production-orders", order => order.Status)
                : null;
            var pending = new List<Task> { stockBalanceCountsTask };

            if (inspectionTask is not null) pending.Add(inspectionTask);
            if (salesTask is not null) pending.Add(salesTask);
            if (purchaseTask is not null) pending.Add(purchaseTask);
            if (productionTask is not null) pending.Add(productionTask);

            await Task.WhenAll(pending);

            if (inspectionTask is not null)
            {
                inspectionsLoaded = true;
                var inspectionResults = await inspectionTask;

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

            sales = salesTask is null ? null : await salesTask;
            purchase = purchaseTask is null ? null : await purchaseTask;
            production = productionTask is null ? null : await productionTask;

            RecordOperationsProblems(sales?.Problems);
            RecordOperationsProblems(purchase?.Problems);
            RecordOperationsProblems(production?.Problems);

            stockBalanceCounts = await stockBalanceCountsTask;
        }

        _hasGroupSummary = group is not null;
        _hasOutstandingInvoices = invoices is not null;
        _showInspections = inspectionsLoaded;
        _salesPipelineLoaded = sales is { Ok: true };
        _purchasePipelineLoaded = purchase is { Ok: true };
        _productionPipelineLoaded = production is { Ok: true };
        _showPipeline = _salesPipelineLoaded || _purchasePipelineLoaded || _productionPipelineLoaded;

        var summaryRows = new Dictionary<Guid, GroupSummaryRow>();

        if (group is not null)
        {
            foreach (var row in group.Rows) summaryRows.TryAdd(row.LegalEntityId, row);
        }

        var invoiceRows = new Dictionary<Guid, List<OutstandingInvoiceRow>>();

        if (invoices is not null)
        {
            foreach (var row in invoices.Rows)
            {
                if (!invoiceRows.TryGetValue(row.LegalEntityId, out var rows))
                {
                    rows = [];
                    invoiceRows[row.LegalEntityId] = rows;
                }

                rows.Add(row);
            }
        }

        foreach (var entity in _entities)
            _entityFacts[entity.Id] = new EntityFacts(
                stockBalanceCounts.GetValueOrDefault(entity.Id),
                summaryRows.GetValueOrDefault(entity.Id),
                invoiceRows.TryGetValue(entity.Id, out var entityInvoices)
                    ? entityInvoices
                    : Array.Empty<OutstandingInvoiceRow>(),
                pendingInspections.GetValueOrDefault(entity.Id),
                sales?.Statuses.GetValueOrDefault(entity.Id) ?? NoStatuses,
                purchase?.Statuses.GetValueOrDefault(entity.Id) ?? NoStatuses,
                production?.Statuses.GetValueOrDefault(entity.Id) ?? NoStatuses);
    }

    private StatusLoad WorkspaceStatusLoad(
        IReadOnlyDictionary<Guid, WorkspaceEntitySummaryRow> rows,
        Func<WorkspaceEntitySummaryRow, IReadOnlyDictionary<string, int>> selector)
    {
        var statuses = new Dictionary<Guid, IReadOnlyDictionary<string, int>>(_entities.Count);

        foreach (var entity in _entities)
            statuses[entity.Id] = rows.TryGetValue(entity.Id, out var row)
                ? selector(row)
                : NoStatuses;

        return new StatusLoad(statuses, true, []);
    }

    private async Task<StatusLoad> LoadOrderStatusesAsync<T>(
        string resource,
        Func<T, string> statusSelector)
    {
        var results = await Task.WhenAll(_entities.Select(entity =>
            Api.GetAllAsync<T>($"{resource}?legalEntityId={entity.Id}")));
        var statuses = new Dictionary<Guid, IReadOnlyDictionary<string, int>>();
        var problems = new List<ApiProblem>();
        var allOk = true;

        for (var index = 0; index < _entities.Count; index++)
        {
            var result = results[index];
            var entity = _entities[index];

            if (!result.Ok || result.Value is null)
            {
                if (result.Problem is not null) problems.Add(result.Problem);
                allOk = false;
                statuses[entity.Id] = NoStatuses;
            }
            else
            {
                statuses[entity.Id] = result.Value
                    .GroupBy(statusSelector, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            }
        }

        return new StatusLoad(statuses, allOk, problems);
    }

    private void RecordOperationsProblems(IReadOnlyList<ApiProblem>? problems)
    {
        if (problems is null) return;

        foreach (var problem in problems) RecordOperationsProblem(problem);
    }

    private sealed record EntityFacts(
        int StockBalanceCount,
        GroupSummaryRow? Summary,
        IReadOnlyList<OutstandingInvoiceRow> OutstandingInvoices,
        int PendingInspections,
        IReadOnlyDictionary<string, int> SalesOrdersByStatus,
        IReadOnlyDictionary<string, int> PurchaseOrdersByStatus,
        IReadOnlyDictionary<string, int> ProductionOrdersByStatus);

    private sealed record StatusLoad(
        Dictionary<Guid, IReadOnlyDictionary<string, int>> Statuses,
        bool Ok,
        IReadOnlyList<ApiProblem> Problems);

    private sealed record PipelineRow(string Label, string Href, int Total, IReadOnlyList<PipelineSegment> Segments);

    private sealed record PipelineSegment(string Bucket, string Label, int Count);

    private sealed record CurrencyTotal(string Currency, decimal Amount);
}