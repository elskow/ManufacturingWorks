using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality;

public partial class QualityPlayground : IDisposable
{
    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;


    private static readonly QualityLane[] Lanes =
    [
        new("pending", "Pending", "draft", "No inspection waits for results."),
        new("in_progress", "In progress", "work", "No inspection is half recorded."),
        new("passed", "Passed", "done", "No inspection has passed."),
        new("failed", "Failed", "danger", "No inspection has failed."),
        new("released", "Released", "done", "No inspection has been released to available."),
        new("disposed", "Disposed", "ended", "Failed stock with every nonconformance disposed appears here.")
    ];

    private bool _loading = true;
    private bool _accessDenied;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _toast;
    private CancellationTokenSource? _toastExpiry;

    private IReadOnlyList<LegalEntity> _entities = [];
    private Guid? _entityId;
    private IReadOnlyList<Item> _items = [];
    private List<Inspection> _inspections = [];
    private string _search = "";
    private readonly HashSet<Guid> _disposed = [];

    private QualityCard? _dragCard;
    private string? _hoveredLane;
    private Inspection? _resultsInspection;
    private bool _resultsDefaultPassed = true;
    private Inspection? _disposeInspection;
    private Inspection? _releaseInspection;
    private string? _releaseQuantity;
    private string? _busyKey;

    private bool CanRead => Session.HasPermission("quality.read");

    private bool CanRecord => Session.HasPermission("quality.inspection.record");

    private bool CanDecide => Session.HasPermission("quality.disposition.decide");

    private bool CanRun(string action) => action switch
    {
        "Record results" => CanRecord,
        "Release stock" or "Record disposition" or "Dispose" => CanDecide,
        _ => false,
    };

    private IReadOnlyList<QualityCard> Cards
    {
        get
        {
            var query = _search.Trim();

            return _inspections
                .Select(ToCard)
                .Where(card => query.Length == 0
                    || card.Inspection.InspectionNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || card.Item.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(card => card.Inspection.InspectionNumber, StringComparer.Ordinal)
                .ToArray();
        }
    }

    private IReadOnlyList<QualityCard> CardsFor(QualityLane lane) =>
        Cards.Where(card => string.Equals(card.Stage, lane.Key, StringComparison.Ordinal)).ToArray();

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        if (!CanRead)
        {
            _accessDenied = true;
            _loading = false;
            return;
        }

        await LoadReferenceAsync();

        _entityId = EntityPreselect is { } preselected && _entities.Any(x => x.Id == preselected)
            ? preselected
            : await Scope.ResolveAsync(_entities);
        Scope.Remember(_entityId);
        await LoadEntityAsync();
        _loading = false;
    }

    private async Task LoadReferenceAsync()
    {
        _pageProblem = null;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value
            .Where(entity => entity.Status == "active")
            .OrderBy(entity => entity.Code, StringComparer.Ordinal)
            .ToArray();

        var items = await Api.GetAllAsync<Item>("items");

        if (items.Ok && items.Value is not null)
        {
            _items = items.Value;
        }
    }

    private async Task LoadEntityAsync()
    {
        _pageProblem = null;
        _inspections = [];

        if (_entityId is not { } entityId)
        {
            return;
        }

        var inspections = await Api.GetAllAsync<Inspection>($"inspections?legalEntityId={entityId}");

        if (!inspections.Ok || inspections.Value is null)
        {
            _pageProblem = inspections.Problem;
            return;
        }

        _inspections = inspections.Value;

        var nonconformances = await Api.GetAllAsync<Nonconformance>($"nonconformances?legalEntityId={entityId}");
        _disposed.Clear();

        if (nonconformances.Ok && nonconformances.Value is not null)
        {
            foreach (var group in nonconformances.Value
                         .Where(row => row.InspectionId is not null)
                         .GroupBy(row => row.InspectionId!.Value))
            {
                if (group.All(row => row.Status == "closed"))
                {
                    _disposed.Add(group.Key);
                }
            }
        }
    }

    private QualityCard ToCard(Inspection inspection)
    {
        var item = _items.FirstOrDefault(candidate => candidate.Id == inspection.ItemId);
        var quantity = inspection.Quantity is { } value
            ? $"{Display.Quantity(value)}"
            : "—";

        if (inspection.Status == "passed" && inspection.ReleasedAt is null && inspection.ReleasedQuantity.Amount > 0)
        {
            quantity = $"{quantity} · {UiText.T("released {0}", Display.Quantity(inspection.ReleasedQuantity))}";
        }
        var stage = inspection.Status switch
        {
            "passed" when inspection.ReleasedAt is not null => "released",
            "failed" when _disposed.Contains(inspection.Id) => "disposed",
            _ => inspection.Status
        };

        return new QualityCard(
            inspection,
            item?.Name ?? item?.Code ?? UiText.T("Item"),
            Display.Label(inspection.SourceType),
            quantity,
            stage);
    }

    private bool CanDrag(QualityCard card) => card.Stage switch
    {
        "pending" or "in_progress" => CanRecord,
        "passed" or "failed" => CanDecide,
        _ => false,
    };

    private static string CardTone(QualityCard card) => card.Stage switch
    {
        "passed" or "released" => "border-l-success",
        "failed" => "border-l-danger",
        "in_progress" => "border-l-warn",
        "disposed" => "border-l-muted",
        _ => "border-l-line-strong"
    };

    private static string DotTone(string tone) => tone switch
    {
        "open" => "bg-accent",
        "work" => "bg-warn",
        "done" => "bg-success",
        "ended" => "bg-muted",
        "danger" => "bg-danger",
        _ => "bg-line-strong"
    };

    private void CloseResults() => _resultsInspection = null;

    private void CloseDispose() => _disposeInspection = null;

    private void CancelRelease()
    {
        _releaseInspection = null;
        _releaseQuantity = null;
    }

    private string ItemCode(QualityCard card) =>
        _items.FirstOrDefault(item => item.Id == card.Inspection.ItemId)?.Code ?? "";

    private string LaneClass(QualityLane lane)
    {
        if (_dragCard is null)
        {
            return "border-line bg-surface-2";
        }

        if (!CanDropOn(lane))
        {
            return "border-line bg-surface-2 opacity-[0.55]";
        }

        return string.Equals(_hoveredLane, lane.Key, StringComparison.Ordinal)
            ? "is-target border-solid border-accent bg-accent-soft shadow-[0_0_0_2px_var(--color-accent)]"
            : "is-target border-dashed border-accent bg-accent-soft";
    }

    private string? DropHint(QualityLane lane) =>
        _dragCard is not null && CanDropOn(lane) ? DropLabel(lane) : null;

    private static string DropLabel(QualityLane lane) => lane.Key switch
    {
        "passed" or "failed" => UiText.T("Drop to record results"),
        "released" => UiText.T("Drop to release stock"),
        "disposed" => UiText.T("Drop to dispose"),
        _ => UiText.T("Drop here")
    };

    private bool CanDropOn(QualityLane lane)
    {
        if (_dragCard is not { } card)
        {
            return false;
        }

        return (card.Stage, lane.Key) switch
        {
            ("pending" or "in_progress", "passed" or "failed") => CanRecord,
            ("passed", "released") => CanDecide,
            ("failed", "disposed") => CanDecide,
            _ => false
        };
    }

    private void StartDrag(QualityCard card)
    {
        if (card.Stage is not ("pending" or "in_progress" or "passed" or "failed"))
        {
            return;
        }

        _dragCard = card;
        _hoveredLane = null;
    }

    private void EndDrag()
    {
        _dragCard = null;
        _hoveredLane = null;
    }

    private void EnterLane(QualityLane lane)
    {
        if (CanDropOn(lane))
        {
            _hoveredLane = lane.Key;
        }
    }

    private void LeaveLane(QualityLane lane)
    {
        if (string.Equals(_hoveredLane, lane.Key, StringComparison.Ordinal))
        {
            _hoveredLane = null;
        }
    }

    private async Task DropOnLane(QualityLane lane)
    {
        if (_dragCard is not { } card || !CanDropOn(lane))
        {
            EndDrag();
            return;
        }

        EndDrag();

        if (lane.Key is "passed" or "failed")
        {
            _resultsDefaultPassed = lane.Key == "passed";
            _resultsInspection = card.Inspection;
            return;
        }

        await ActAsync(card, lane.Key);
    }

    private Task ActFromButtonAsync(QualityCard card, string action)
    {
        if (action == "Record results")
        {
            _resultsDefaultPassed = true;
            _resultsInspection = card.Inspection;
            return Task.CompletedTask;
        }

        if (action == "Release stock")
        {
            _releaseQuantity = null;
            _releaseInspection = card.Inspection;
            return Task.CompletedTask;
        }

        if (action is "Dispose" or "Record disposition")
        {
            _disposeInspection = card.Inspection;
        }

        return Task.CompletedTask;
    }

    private Task ActAsync(QualityCard card, string laneKey)
    {
        if (laneKey == "released")
        {
            _releaseQuantity = null;
            _releaseInspection = card.Inspection;
            return Task.CompletedTask;
        }

        if (laneKey == "disposed")
        {
            _disposeInspection = card.Inspection;
        }

        return Task.CompletedTask;
    }

    private async Task ConfirmReleaseAsync()
    {
        if (_releaseInspection is not { } inspection)
        {
            return;
        }

        var quantity = _releaseQuantity;
        _releaseInspection = null;
        _releaseQuantity = null;
        await ReleaseAsync(inspection, quantity);
    }

    private async Task ReleaseAsync(Inspection inspection, string? quantity)
    {
        _busyKey = $"release:{inspection.Id}";
        _actionProblem = null;

        var releaseUom = inspection.Quantity?.Uom
            ?? _items.FirstOrDefault(x => x.Id == inspection.ItemId)?.BaseUom
            ?? "";
        object payload = string.IsNullOrWhiteSpace(quantity)
            ? new { decision = "accept", appliesToStockStatus = "available" }
            : new
            {
                decision = "accept",
                appliesToStockStatus = "available",
                quantity = new { value = quantity.Trim(), uom = releaseUom },
            };
        var quantityKey = string.IsNullOrWhiteSpace(quantity) ? "remaining" : quantity.Trim();
        var result = await Api.PostAsync<Disposition>(
            $"inspections/{inspection.Id}/release",
            payload,
            idempotencyKey: $"playground:release:{inspection.Id}:{inspection.Version}:{inspection.ReleasedQuantity.Amount}:{quantityKey}");

        _busyKey = null;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        await LoadEntityAsync();
        ShowToast(UiText.T("{0} released {1} to available stock.", inspection.InspectionNumber, Display.Quantity(result.Value.Quantity)));
    }

    private async Task ReverseReleaseAsync(Inspection inspection)
    {
        _busyKey = $"reverse-release:{inspection.Id}";
        _actionProblem = null;

        var result = await Api.PostAsync<Disposition>(
            $"inspections/{inspection.Id}/release/reverse",
            null,
            idempotencyKey: $"playground:reverse-release:{inspection.Id}:{inspection.Version}:{inspection.ReleasedQuantity.Amount}:{inspection.ReleaseDispositionId?.ToString("N") ?? "none"}");

        _busyKey = null;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        await LoadEntityAsync();
        ShowToast(UiText.T("{0} returned {1} to quality hold.", inspection.InspectionNumber, Display.Quantity(result.Value.Quantity)));
    }

    private async Task CompleteResultsAsync(string message)
    {
        _resultsInspection = null;
        await LoadEntityAsync();
        ShowToast(message);
    }

    private async Task CompleteDisposeAsync(string message)
    {
        _disposeInspection = null;
        await LoadEntityAsync();
        ShowToast(message);
    }

    private async Task EntityChangedAsync()
    {
        Scope.Remember(_entityId);
        _actionProblem = null;

        if (_entityId is { } entityId)
        {
            Nav.NavigateTo($"/quality/gates?entity={entityId}", replace: true);
        }

        await LoadEntityAsync();
    }

    private void ClearSearch() => _search = "";

    private string EntityTimezone =>
        _entities.FirstOrDefault(entity => entity.Id == _entityId)?.TimeZone ?? "";

    private async Task RefreshAsync() => await LoadEntityAsync();


    private void ShowToast(string message)
    {
        _toast = message;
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
    }

    public void Dispose() => _toastExpiry?.Cancel();

    private sealed record QualityLane(string Key, string Label, string Tone, string EmptyHint);

    private string ReleasePrompt(Inspection inspection)
    {
        var inspected = inspection.Quantity is { } quantity
            ? Display.Quantity(quantity)
            : UiText.T("the inspected quantity");
        var released = Display.Quantity(inspection.ReleasedQuantity);
        return UiText.T(
            "Release stock from {0} for {1} to available stock. Inspected: {2}; already released: {3}. Reversing is possible only while the stock remains available.",
            inspection.InspectionNumber,
            QualitySupport.ItemLabel(_items, inspection.ItemId),
            inspected,
            released);
    }

    private string ReverseReleasePrompt(Inspection inspection) =>
        UiText.T(
            "Return the released quantity of {0} from {1} to quality hold? Only stock that is still available can be reversed.",
            QualitySupport.ItemLabel(_items, inspection.ItemId),
            inspection.InspectionNumber);

    private sealed record QualityCard(
        Inspection Inspection,
        string Item,
        string Source,
        string Quantity,
        string Stage);
}
