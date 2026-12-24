using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Approvals
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<LegalEntity> _entities = [];
    private List<ApprovalInstance> _instances = [];
    private ApprovalInstance? _selected;

    private string _statusFilter = "";
    private string _documentTypeFilter = "";
    private Guid? _legalEntityFilter;
    private string _reason = "";

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            _loading = false;
            return;
        }

        await LoadAsync();
        _loading = false;
    }

    private async Task LoadAsync()
    {
        _pageProblem = null;
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (entities.Ok && entities.Value is not null)
        {
            _entities = entities.Value.ToList();
        }
        else
        {
            _entities = [];
        }

        await LoadInstancesAsync();
    }

    private async Task LoadInstancesAsync()
    {
        _pageProblem = null;
        var parameters = new List<string>();

        if (!string.IsNullOrWhiteSpace(_statusFilter))
        {
            parameters.Add($"status={Uri.EscapeDataString(_statusFilter)}");
        }

        if (!string.IsNullOrWhiteSpace(_documentTypeFilter))
        {
            parameters.Add($"documentType={Uri.EscapeDataString(_documentTypeFilter.Trim())}");
        }

        if (_legalEntityFilter is { } entityId && entityId != Guid.Empty)
        {
            parameters.Add($"legalEntityId={entityId}");
        }

        var path = parameters.Count == 0
            ? "approval-instances"
            : $"approval-instances?{string.Join('&', parameters)}";
        var result = await Api.GetAllAsync<ApprovalInstance>(path);

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            _instances = [];
            return;
        }

        _instances = result.Value.ToList();

        if (_selected is { } selected)
        {
            _selected = _instances.FirstOrDefault(x => x.InstanceId == selected.InstanceId) ?? selected;
        }
    }

    private async Task ApplyFiltersAsync()
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        await LoadInstancesAsync();
        _busy = false;
    }

    private async Task ResetFiltersAsync()
    {
        _statusFilter = "";
        _documentTypeFilter = "";
        _legalEntityFilter = null;
        await ApplyFiltersAsync();
    }

    private void OpenDetail(ApprovalInstance instance)
    {
        _selected = instance;
        _reason = "";
        _actionProblem = null;
        _success = null;
    }

    private void CloseDetail()
    {
        _selected = null;
        _reason = "";
        _actionProblem = null;
    }

    private Task ApproveAsync() => DecideAsync(false);

    private Task RejectAsync() => DecideAsync(true);

    private async Task DecideAsync(bool reject)
    {
        if (_selected is not { } selected)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        var reason = _reason.Trim();

        if (reject && reason.Length == 0)
        {
            _actionProblem = FieldProblem("reason", UiText.T("Enter a reason to reject this approval."));
            return;
        }

        if (reason.Length > 512)
        {
            _actionProblem = FieldProblem("reason", UiText.T("A reason may not exceed 512 characters."));
            return;
        }

        _busy = true;
        var action = reject ? "reject" : "approve";
        var result = await Api.PostAsync<ApprovalInstance>(
            $"approval-instances/{selected.InstanceId}/{action}",
            new { reason = reason.Length == 0 ? null : reason },
            ifMatch: selected.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _selected = result.Value;
        _reason = "";
        _success = reject
            ? UiText.T("Approval instance #{0} rejected.", result.Value.InstanceNumber)
            : UiText.T("Approval instance #{0} approved.", result.Value.InstanceNumber);
        await LoadInstancesAsync();
    }

    private string EntityLabel(Guid entityId)
    {
        var entity = _entities.FirstOrDefault(x => x.Id == entityId);
        return entity is null ? ShortId(entityId) : $"{entity.Code} · {entity.Name}";
    }

    private static string ShortId(Guid id) => id.ToString()[..8];

    private static string? Invalid(ApiProblem? problem, string field) =>
        problem?.Fields.ContainsKey(field) == true ? "true" : null;

    private static string? DescribedBy(string? hintId, string errorId, ApiProblem? problem, string field) =>
        problem?.Fields.ContainsKey(field) == true
            ? string.IsNullOrWhiteSpace(hintId) ? errorId : $"{hintId} {errorId}"
            : hintId;

    private static string? FieldMessage(ApiProblem? problem, string field) =>
        problem?.Fields.TryGetValue(field, out var message) == true ? message : null;

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
