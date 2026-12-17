using Microsoft.AspNetCore.Components;
using System.Globalization;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Nonconformances;

public partial class NonconformancesPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? Preselect { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<Item> _items = [];
    private List<LotView> _lots = [];
    private List<Inspection> _inspections = [];
    private List<Nonconformance> _nonconformances = [];
    private string _nonconformanceFilter = "";
    private string? _nonconformanceStatusFilter;
    private Nonconformance? _selectedNonconformance;
    private NonconformanceCreate? _nonconformanceCreate;
    private Guid? _appliedPreselect;
    private Guid? _loadedEntityId;

    private Nonconformance? _dispositionNonconformance;
    private string _dispositionDecision = "accept";
    private string _dispositionQuantity = "";

    private bool _canInspect => Session.HasPermission("quality.inspect");

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId != _loadedEntityId)
        {
            _loadedEntityId = EntityId;
            _pageProblem = null;
            _actionProblem = null;
            _success = null;
            _selectedNonconformance = null;
            _dispositionNonconformance = null;
            _appliedPreselect = null;
            _nonconformanceStatusFilter = null;
            _nonconformanceFilter = "";

            if (EntityId is null)
            {
                _items = [];
                _lots = [];
                _inspections = [];
                _nonconformances = [];
            }
            else
            {
                await LoadAsync();
            }
        }

        ApplyPreselect();
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var items = await Api.GetAllAsync<Item>("items");
        var lots = await Api.GetAllAsync<LotView>("lots");
        var inspections = await Api.GetAllAsync<Inspection>($"inspections?legalEntityId={entityId}");
        var nonconformances = await Api.GetAllAsync<Nonconformance>($"nonconformances?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!inspections.Ok || inspections.Value is null)
        {
            _pageProblem = inspections.Problem;
            return;
        }

        if (!nonconformances.Ok || nonconformances.Value is null)
        {
            _pageProblem = nonconformances.Problem;
            return;
        }

        _items = items.Value;
        _lots = lots.Ok && lots.Value is not null ? lots.Value : [];
        _inspections = inspections.Value;
        _nonconformances = nonconformances.Value;
    }

    private void ApplyPreselect()
    {
        if (!Active
            || Preselect is not { } nonconformanceId
            || _appliedPreselect == nonconformanceId
            || _nonconformances.Count == 0)
        {
            return;
        }

        var nonconformance = _nonconformances.FirstOrDefault(x => x.Id == nonconformanceId);

        if (nonconformance is null)
        {
            return;
        }

        _appliedPreselect = nonconformanceId;
        _selectedNonconformance = nonconformance;
    }

    private void SelectNonconformance(Nonconformance nonconformance) =>
        _selectedNonconformance = _selectedNonconformance?.Id == nonconformance.Id ? null : nonconformance;

    private async Task NonconformanceCreatedAsync(Nonconformance nonconformance)
    {
        _nonconformanceCreate?.Close();
        _success = $"Nonconformance {nonconformance.NonconformanceNumber} recorded.";
        await LoadAsync();
    }

    private void StartDisposition(Nonconformance nonconformance)
    {
        _actionProblem = null;
        _selectedNonconformance = null;
        _dispositionNonconformance = nonconformance;
        _dispositionDecision = "accept";
        _dispositionQuantity = nonconformance.RemainingQuantity.Amount.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private void DispositionDecisionChanged() => _actionProblem = null;

    private void CancelDisposition() => _dispositionNonconformance = null;

    private async Task CreateDispositionAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_dispositionNonconformance is not { } nonconformance)
        {
            return;
        }

        if (!QualitySupport.TryPositive(_dispositionQuantity, out _))
        {
            _actionProblem = QualitySupport.Missing("quantity", "Enter a quantity greater than zero.");
            return;
        }

        var idempotencyKey = $"web-disposition:{nonconformance.Id}:{nonconformance.Version}:{_dispositionDecision}:{_dispositionQuantity}";

        _busy = true;
        var result = await Api.PostAsync<Nonconformance>(
            $"nonconformances/{nonconformance.Id}/dispositions",
            new
            {
                decision = _dispositionDecision,
                quantity = new { value = _dispositionQuantity, uom = nonconformance.RemainingQuantity.Uom },
                appliesToStockStatus = TargetStatus(_dispositionDecision),
            },
            idempotencyKey: idempotencyKey,
            ifMatch: nonconformance.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Disposition recorded on {nonconformance.NonconformanceNumber}.";
        _dispositionNonconformance = null;
        _selectedNonconformance = null;
        await LoadAsync();
    }

    private List<(string Status, int Count)> NonconformanceStatusGroups =>
        _nonconformances.GroupBy(nonconformance => nonconformance.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<Nonconformance> FilteredNonconformances
    {
        get
        {
            var scoped = _nonconformanceStatusFilter is { } status
                ? _nonconformances.Where(nonconformance => nonconformance.Status == status)
                : _nonconformances;
            var query = _nonconformanceFilter.Trim();
            return query.Length == 0
                ? scoped.ToList()
                : scoped.Where(nonconformance => MatchesNonconformance(nonconformance, query)).ToList();
        }
    }

    private bool MatchesNonconformance(Nonconformance nonconformance, string query) =>
        nonconformance.NonconformanceNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || QualitySupport.ItemLabel(_items, nonconformance.ItemId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || QualitySupport.InspectionNumber(_inspections, nonconformance.InspectionId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || QualitySupport.LotLabel(_lots, nonconformance.LotId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Quantity(nonconformance.QuantityAffected).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Quantity(nonconformance.RemainingQuantity).Contains(query, StringComparison.OrdinalIgnoreCase)
        || nonconformance.ReasonCode.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(nonconformance.Status).Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string TargetStatus(string decision) => decision switch
    {
        "accept" => "available",
        "scrap" => "scrap",
        _ => "blocked",
    };
}
