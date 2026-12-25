using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.CorrectiveActions;

public partial class CorrectiveActionsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<Item> _items = [];
    private List<Membership> _members = [];
    private List<Nonconformance> _nonconformances = [];
    private List<CorrectiveAction> _correctiveActions = [];
    private string _correctiveActionFilter = "";
    private string? _correctiveActionStatusFilter;
    private CorrectiveAction? _selectedAction;
    private CorrectiveAction? _closingAction;
    private CorrectiveAction? _linkingAction;
    private Guid? _linkNonconformanceId;
    private CorrectiveActionCreate? _correctiveActionCreate;
    private string _capaVerificationNote = "";
    private Guid? _defaultOwnerId;
    private Guid? _loadedEntityId;

    private bool CanCapaManage => Session.HasPermission("quality.capa.manage");

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId == _loadedEntityId)
        {
            return;
        }

        _loadedEntityId = EntityId;
        _pageProblem = null;
        _actionProblem = null;
        _success = null;
        _closingAction = null;
        _linkingAction = null;
        _linkNonconformanceId = null;
        _selectedAction = null;
        _correctiveActionStatusFilter = null;
        _correctiveActionFilter = "";

        if (EntityId is null)
        {
            _items = [];
            _members = [];
            _nonconformances = [];
            _correctiveActions = [];
            return;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var items = await Api.GetAllAsync<Item>("items");
        var members = await Api.GetAllAsync<Membership>("memberships");
        var nonconformances = await Api.GetAllAsync<Nonconformance>($"nonconformances?legalEntityId={entityId}");
        var correctiveActions = await Api.GetAllAsync<CorrectiveAction>($"corrective-actions?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!nonconformances.Ok || nonconformances.Value is null)
        {
            _pageProblem = nonconformances.Problem;
            return;
        }

        if (!correctiveActions.Ok || correctiveActions.Value is null)
        {
            _pageProblem = correctiveActions.Problem;
            return;
        }

        _items = items.Value;
        _members = members.Ok && members.Value is not null ? members.Value : [];
        _nonconformances = nonconformances.Value;
        _correctiveActions = correctiveActions.Value;
        _defaultOwnerId = _members.FirstOrDefault(x => x.UserId == Session.UserId)?.UserId
            ?? Session.UserId
            ?? _members.FirstOrDefault(x => x.Status == "active")?.UserId;
    }

    private void SelectAction(CorrectiveAction action) =>
        _selectedAction = _selectedAction?.Id == action.Id ? null : action;

    private void StartClose(CorrectiveAction action)
    {
        _actionProblem = null;
        _selectedAction = null;
        _closingAction = action;
        _capaVerificationNote = "";
    }

    private void CancelClose() => _closingAction = null;

    private IReadOnlyList<Nonconformance> LinkableNonconformances(CorrectiveAction action) =>
        _nonconformances
            .Where(nonconformance => nonconformance.Status == "open"
                && !nonconformance.IsVoided
                && nonconformance.LegalEntityId == action.LegalEntityId
                && !action.NonconformanceIds.Contains(nonconformance.Id))
            .OrderBy(nonconformance => nonconformance.NonconformanceNumber, StringComparer.Ordinal)
            .ToArray();

    private void StartLink(CorrectiveAction action)
    {
        _actionProblem = null;
        _selectedAction = null;
        _closingAction = null;
        _linkingAction = action;
        _linkNonconformanceId = null;
    }

    private void CancelLink()
    {
        _linkingAction = null;
        _linkNonconformanceId = null;
    }

    private async Task LinkNonconformanceAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_linkingAction is not { } action)
        {
            return;
        }

        if (_linkNonconformanceId is not { } nonconformanceId)
        {
            _actionProblem = QualitySupport.Missing("nonconformanceId", UiText.T("Choose a nonconformance to link."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<CorrectiveAction>(
            $"corrective-actions/{action.Id}/nonconformances",
            new { nonconformanceId },
            ifMatch: action.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Nonconformance linked to {0}.", result.Value.ActionNumber);
        CancelLink();
        await LoadAsync();
        _selectedAction = _correctiveActions.FirstOrDefault(candidate => candidate.Id == action.Id);
    }

    private async Task CloseCorrectiveActionAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_closingAction is not { } action)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_capaVerificationNote))
        {
            _actionProblem = QualitySupport.Missing("verificationNote", UiText.T("Enter the verification note."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<CorrectiveAction>(
            $"corrective-actions/{action.Id}/close",
            new { verificationNote = _capaVerificationNote.Trim() },
            ifMatch: action.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Corrective action {0} closed.", result.Value.ActionNumber);
        _closingAction = null;
        await LoadAsync();
    }

    private async Task CorrectiveActionCreatedAsync(CorrectiveAction action)
    {
        _correctiveActionCreate?.Close();
        _success = UiText.T("Corrective action {0} created.", action.ActionNumber);
        await LoadAsync();
    }

    private string OwnerLabel(Guid ownerId) =>
        _members.FirstOrDefault(x => x.UserId == ownerId)?.Email
        ?? (ownerId == Session.UserId ? Session.Email : null)
        ?? QualitySupport.ShortId(ownerId);

    private List<(string Status, int Count)> CorrectiveActionStatusGroups =>
        _correctiveActions.GroupBy(action => action.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<CorrectiveAction> FilteredCorrectiveActions
    {
        get
        {
            var scoped = _correctiveActionStatusFilter is { } status
                ? _correctiveActions.Where(action => action.Status == status)
                : _correctiveActions;
            var query = _correctiveActionFilter.Trim();
            return query.Length == 0
                ? scoped.ToList()
                : scoped.Where(action => MatchesCorrectiveAction(action, query)).ToList();
        }
    }

    private bool MatchesCorrectiveAction(CorrectiveAction action, string query) =>
        action.ActionNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || OwnerLabel(action.OwnerId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || action.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
        || (action.RootCause?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || (action.ActionTaken?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || Display.Label(action.Status).Contains(query, StringComparison.OrdinalIgnoreCase);

    private bool IsOverdue(CorrectiveAction action) =>
        action.Status == "open"
        && string.CompareOrdinal(action.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), QualitySupport.Today(Timezone)) < 0;
}
