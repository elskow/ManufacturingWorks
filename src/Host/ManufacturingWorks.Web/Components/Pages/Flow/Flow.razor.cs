using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow : IDisposable
{
    [Parameter] public string? Board { get; set; }

    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    [Inject] private FlowChains Chains { get; set; } = default!;

    private bool _loading = true;
    private bool _accessDenied;
    private string? _loadedBoard;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _referenceProblem;
    private FlowCard? _failedCard;
    private Guid? _entityId;
    private IReadOnlyList<LegalEntity> _entities = [];
    private IReadOnlyList<BusinessPartner> _partners = [];
    private IReadOnlyList<Item> _items = [];
    private List<SalesOrder> _salesOrders = [];
    private List<PurchaseOrder> _purchaseOrders = [];
    private List<ProductionOrder> _productionOrders = [];
    private string _search = "";
    private bool _overdueOnly;
    private bool _showEnded;
    private string? _openMenuKey;
    private FlowCard? _dragCard;
    private string? _hoveredColumn;
    private string? _busyKey;
    private string? _toast;
    private string? _toastHref;
    private CancellationTokenSource? _toastExpiry;
    private FlowDialog? _dialog;
    private string _dialogReason = "";
    private string? _dialogError;
    private SalesOrder? _shipOrder;
    private PurchaseOrder? _receiveOrder;
    private ProductionOrder? _runOrder;
    private FlowCard? _chainCard;
    private ChainPlan? _chainPlan;
    private IReadOnlyList<ChainStepResult> _chainProgress = [];
    private ChainResult? _chainResult;
    private bool _chainBusy;
    private CancellationTokenSource? _chainToken;


    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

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

        if (EntityPreselect != _entityId)
        {
            SyncEntityQuery();
        }

        await LoadBoardAsync();

        _loadedBoard = CurrentBoard;
        _loading = false;
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_loading || !Session.IsAuthenticated)
        {
            return;
        }

        var boardChanged = !string.Equals(_loadedBoard, CurrentBoard, StringComparison.Ordinal);
        var requestedValid = EntityPreselect is { } requested
            && _entities.Any(entity => entity.Id == requested);
        var entityInvalid = EntityPreselect is not null && !requestedValid;
        var entityPreselected = requestedValid && EntityPreselect != _entityId;

        if (!boardChanged && !entityPreselected && !entityInvalid)
        {
            if (EntityPreselect is null && _entityId is not null)
            {
                SyncEntityQuery();
            }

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
        if (EntityPreselect is { } requested && _entities.Any(entity => entity.Id == requested))
        {
            return requested;
        }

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
    }

    private void HandleScopeChanged()
    {
        if (_loading || !Session.IsAuthenticated)
        {
            return;
        }

        var selected = Scope.LegalEntityId;

        if (selected == _entityId)
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            if (selected == _entityId)
            {
                return;
            }

            if (selected is { } entityId && !_entities.Any(entity => entity.Id == entityId))
            {
                await LoadReferenceAsync();
            }

            _entityId = selected is { } entity && _entities.Any(candidate => candidate.Id == entity)
                ? entity
                : await ResolveEntityAsync();

            if (_entityId is not null)
            {
                Scope.Remember(_entityId);
            }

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

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value
            .Where(entity => string.Equals(entity.Status, "active", StringComparison.Ordinal))
            .OrderBy(entity => entity.Code, StringComparer.Ordinal)
            .ToArray();

        if (Session.HasPermission("masterdata.partner.read"))
        {
            var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");

            if (partners.Ok && partners.Value is not null)
            {
                _partners = partners.Value;
            }
            else
            {
                _referenceProblem ??= partners.Problem;
            }
        }

        if (Session.HasPermission("masterdata.item.read"))
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (items.Ok && items.Value is not null)
            {
                _items = items.Value;
            }
            else
            {
                _referenceProblem ??= items.Problem;
            }
        }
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

                _purchaseOrders = orders.Value
                    .Where(order => order.LegalEntityId == entityId)
                    .ToList();
                break;

            case WorkflowCatalog.PlanToProduceBoard:
                var productionOrders = await Api.GetAllAsync<ProductionOrder>($"production-orders?legalEntityId={entityId}");

                if (!productionOrders.Ok || productionOrders.Value is null)
                {
                    _pageProblem = productionOrders.Problem;
                    return;
                }

                _productionOrders = productionOrders.Value
                    .Where(order => order.LegalEntityId == entityId)
                    .ToList();
                break;

            default:
                var salesOrders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");

                if (!salesOrders.Ok || salesOrders.Value is null)
                {
                    _pageProblem = salesOrders.Problem;
                    return;
                }

                _salesOrders = salesOrders.Value
                    .Where(order => order.LegalEntityId == entityId)
                    .ToList();
                break;
        }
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

    private async Task CloseFlowMenusAsync() =>
        await CircuitClosed.IgnoreAsync(() => JS.InvokeVoidAsync("mwShell.closeFlowMenus").AsTask());

    private static string NewKey(string kind) => $"flow:{kind}:{Guid.NewGuid():N}:1";

    public void Dispose()
    {
        Scope.Changed -= HandleScopeChanged;
        _toastExpiry?.Cancel();
        _chainToken?.Cancel();
        _chainToken?.Dispose();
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