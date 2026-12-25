using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow : IDisposable
{
    private bool _accessDenied;
    private ApiProblem? _actionProblem;
    private string? _busyKey;
    private bool _chainBusy;
    private FlowCard? _chainCard;
    private ChainPlan? _chainPlan;
    private IReadOnlyList<ChainStepResult> _chainProgress = [];
    private ChainResult? _chainResult;
    private CancellationTokenSource? _chainToken;
    private FlowDialog? _dialog;
    private string? _dialogError;
    private string _dialogReason = "";
    private FlowCard? _dragCard;
    private IReadOnlyList<LegalEntity> _entities = [];
    private Guid? _entityId;
    private FlowCard? _failedCard;
    private string? _hoveredColumn;
    private IReadOnlyList<Item> _items = [];
    private string? _loadedBoard;

    private bool _loading = true;
    private string? _openMenuKey;
    private bool _overdueOnly;
    private ApiProblem? _pageProblem;
    private IReadOnlyList<BusinessPartner> _partners = [];
    private List<ProductionOrder> _productionOrders = [];
    private List<PurchaseOrder> _purchaseOrders = [];
    private PurchaseOrder? _receiveOrder;
    private ApiProblem? _referenceProblem;
    private ProductionOrder? _runOrder;
    private List<SalesOrder> _salesOrders = [];
    private string _search = "";
    private SalesOrder? _shipOrder;
    private bool _showEnded;
    private string? _toast;
    private CancellationTokenSource? _toastExpiry;
    private string? _toastHref;
    private int _boardVersion;
    private IReadOnlyList<FlowCard> _allCards = [];
    private int _allCardsVersion = -1;
    private string? _allCardsBoard;
    private IReadOnlyList<FlowCard> _cards = [];
    private int _cardsVersion = -1;
    private string? _cardsBoard;
    private Guid? _cardsEntityId;
    private string? _cardsSearch;
    private bool _cardsOverdueOnly;
    private bool _cardsShowEnded;
    private DateOnly _cardsToday;
    private int _visibleCardTotal;
    private int _endedCount;
    private int _overdueCount;
    private (Guid? EntityId, TimeZoneInfo? Zone)? _zoneCache;
    [Parameter] public string? Board { get; set; }

    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private NavigationManager Nav { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

    [Inject] private WorkspaceScope Scope { get; set; } = null!;

    [Inject] private FlowChains Chains { get; set; } = null!;

    public void Dispose()
    {
        Scope.Changed -= HandleScopeChanged;
        _toastExpiry?.Cancel();
        _chainToken?.Cancel();
        _chainToken?.Dispose();
    }


    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated) return;

        if (Board is null
            || !WorkflowCatalog.IsKnownBoard(CurrentBoard)
            || !string.Equals(Board, CurrentBoard, StringComparison.OrdinalIgnoreCase))
        {
            var target = EntityPreselect is { } preselectedEntity
                ? $"/flow/{CurrentBoard}?entity={preselectedEntity}"
                : $"/flow/{CurrentBoard}";
            Nav.NavigateTo(target, replace: true);
        }

        Scope.Changed += HandleScopeChanged;

        await LoadReferenceAsync();

        _entityId = await ResolveEntityAsync();
        Scope.Remember(_entityId);

        if (EntityPreselect != _entityId) SyncEntityQuery();

        await LoadBoardAsync();

        _loadedBoard = CurrentBoard;
        _loading = false;
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_loading || !Session.IsAuthenticated) return;

        var boardChanged = !string.Equals(_loadedBoard, CurrentBoard, StringComparison.Ordinal);
        var requestedValid = EntityPreselect is { } requested
                             && _entities.Any(entity => entity.Id == requested);
        var entityInvalid = EntityPreselect is not null && !requestedValid;
        var entityPreselected = requestedValid && EntityPreselect != _entityId;

        if (!boardChanged && !entityPreselected && !entityInvalid)
        {
            if (EntityPreselect is null && _entityId is not null) SyncEntityQuery();

            return;
        }

        if (boardChanged)
        {
            _loadedBoard = CurrentBoard;
            _search = "";
            _overdueOnly = false;
            _openMenuKey = null;
            _dragCard = null;
            _hoveredColumn = null;
            _actionProblem = null;
            _failedCard = null;
        }

        if (entityInvalid)
        {
            _entityId = await ResolveEntityAsync();
            Scope.Remember(_entityId);
            SyncEntityQuery();
            ClearBoard();
        }
        else if (entityPreselected)
        {
            _entityId = EntityPreselect;
            Scope.Remember(_entityId);
            ClearBoard();
        }

        await LoadBoardAsync();
    }

    private async Task<Guid?> ResolveEntityAsync()
    {
        if (EntityPreselect is { } requested && _entities.Any(entity => entity.Id == requested)) return requested;

        return await Scope.ResolveAsync(_entities);
    }

    private void ClearBoard()
    {
        _salesOrders = [];
        _purchaseOrders = [];
        _productionOrders = [];
        _openMenuKey = null;
        _failedCard = null;
        _actionProblem = null;
        InvalidateBoardCache();
    }

    private void HandleScopeChanged()
    {
        if (_loading || !Session.IsAuthenticated) return;

        var selected = Scope.LegalEntityId;

        if (selected == _entityId) return;

        _ = InvokeAsync(async () =>
        {
            if (selected == _entityId) return;

            if (selected is { } entityId && !_entities.Any(entity => entity.Id == entityId)) await LoadReferenceAsync();

            _entityId = selected is { } entity && _entities.Any(candidate => candidate.Id == entity)
                ? entity
                : await ResolveEntityAsync();

            if (_entityId is not null) Scope.Remember(_entityId);

            SyncEntityQuery();
            ClearBoard();
            await LoadBoardAsync();
            StateHasChanged();
        });
    }

    private async Task LoadReferenceAsync()
    {
        _pageProblem = null;
        _referenceProblem = null;

        var entitiesTask = Api.GetAllAsync<LegalEntity>("legal-entities");
        Task<ApiResponse<List<BusinessPartner>>>? partnersTask = Session.HasPermission("masterdata.partner.read")
            ? Api.GetAllAsync<BusinessPartner>("business-partners")
            : null;
        Task<ApiResponse<List<Item>>>? itemsTask = Session.HasPermission("masterdata.item.read")
            ? Api.GetAllAsync<Item>("items")
            : null;
        var pending = new List<Task> { entitiesTask };

        if (partnersTask is not null) pending.Add(partnersTask);
        if (itemsTask is not null) pending.Add(itemsTask);

        await Task.WhenAll(pending);

        var entities = await entitiesTask;

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value
            .Where(entity => string.Equals(entity.Status, "active", StringComparison.Ordinal))
            .OrderBy(entity => entity.Code, StringComparer.Ordinal)
            .ToArray();
        _zoneCache = null;

        if (partnersTask is not null)
        {
            var partners = await partnersTask;

            if (partners.Ok && partners.Value is not null)
                _partners = partners.Value;
            else
                _referenceProblem ??= partners.Problem;
        }

        if (itemsTask is not null)
        {
            var items = await itemsTask;

            if (items.Ok && items.Value is not null)
                _items = items.Value;
            else
                _referenceProblem ??= items.Problem;
        }

        InvalidateBoardCache();
    }

    private async Task LoadBoardAsync()
    {
        _pageProblem = null;
        _accessDenied = false;

        if (_entityId is not { } entityId)
        {
            _accessDenied = true;
            ClearBoard();
            return;
        }

        if (!Session.HasPermission(ReadPermission))
        {
            _accessDenied = true;
            return;
        }

        switch (CurrentBoard)
        {
            case WorkflowCatalog.ProcureToPayBoard:
                var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");

                if (!orders.Ok || orders.Value is null)
                {
                    _pageProblem = orders.Problem;
                    return;
                }

                _purchaseOrders = orders.Value.ToList();
                break;

            case WorkflowCatalog.PlanToProduceBoard:
                var productionOrders =
                    await Api.GetAllAsync<ProductionOrder>($"production-orders?legalEntityId={entityId}");

                if (!productionOrders.Ok || productionOrders.Value is null)
                {
                    _pageProblem = productionOrders.Problem;
                    return;
                }

                _productionOrders = productionOrders.Value.ToList();
                break;

            default:
                var salesOrders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");

                if (!salesOrders.Ok || salesOrders.Value is null)
                {
                    _pageProblem = salesOrders.Problem;
                    return;
                }

                _salesOrders = salesOrders.Value.ToList();
                break;
        }

        InvalidateBoardCache();
    }

    private void ShowToast(string message, string? href)
    {
        _toast = message;
        _toastHref = href;
        _toastExpiry?.Cancel();
        _toastExpiry = new CancellationTokenSource();
        _ = HideToastAsync(_toastExpiry.Token);
    }

    private async Task HideToastAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(7), token);
            await InvokeAsync(() =>
            {
                _toast = null;
                _toastHref = null;
                StateHasChanged();
            });
        }
        catch (TaskCanceledException)
        {
            return;
        }
    }

    private void DismissToast()
    {
        _toastExpiry?.Cancel();
        _toast = null;
        _toastHref = null;
    }

    private async Task CloseFlowMenusAsync()
    {
        await CircuitClosed.IgnoreAsync(() => Js.InvokeVoidAsync("mwShell.closeFlowMenus").AsTask());
    }

    private static string NewKey(string kind)
    {
        return $"flow:{kind}:{Guid.NewGuid():N}:1";
    }

    private enum FlowKind
    {
        Sales,
        Procurement,
        Manufacturing
    }

    private enum FlowAction
    {
        Confirm,
        Reserve,
        Submit,
        Reject,
        Issue,
        Close,
        Release,
        Ship,
        Receive,
        Run,
        Complete,
        Cancel
    }

    private sealed record FlowMove(string ColumnKey, string Label, FlowAction Action);

    private sealed record FlowCard(
        FlowKind Kind,
        Guid Id,
        int Version,
        string Number,
        string Party,
        string KindLabel,
        string Status,
        string StageKey,
        string Tone,
        string Amount,
        string DateLabel,
        DateOnly SortDate,
        string ProgressLabel,
        double Progress,
        string OpenHref,
        string? NextHint,
        string? ChainLabel,
        IReadOnlyList<FlowMove> Moves)
    {
        public string Key => $"{(int)Kind}:{Id}";
    }

    private sealed record FlowDialog(
        FlowCard Card,
        FlowMove Move,
        bool CreditOverride,
        string Title,
        string Prompt,
        bool ReasonRequired,
        bool ShowReason,
        string ConfirmLabel);
}