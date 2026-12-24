using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.ReasonCodes;

public partial class QualityReasonCodesPanel
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private bool _loaded;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<QualityReasonCode> _reasonCodes = [];
    private CreatePanel? _panel;
    private string _code = "";
    private string _description = "";

    private bool _canManage => Session.HasPermission("quality.plan.manage");

    protected override async Task OnInitializedAsync()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _pageProblem = null;

        var result = await Api.GetAllAsync<QualityReasonCode>("quality-reason-codes");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            _reasonCodes = [];
            _loading = false;
            return;
        }

        _reasonCodes = result.Value
            .OrderBy(row => row.Code, StringComparer.Ordinal)
            .ToList();
        _loading = false;
    }

    private void CloseForm()
    {
        _actionProblem = null;
        _panel?.Close();
    }

    private async Task CreateReasonCodeAsync()
    {
        _actionProblem = null;
        _success = null;

        var code = _code.Trim();
        var description = _description.Trim();

        if (code.Length == 0)
        {
            _actionProblem = QualitySupport.Missing("code", UiText.T("Enter a reason code."));
            return;
        }

        if (code.Length > 48)
        {
            _actionProblem = QualitySupport.Missing("code", UiText.T("A reason code may not exceed 48 characters."));
            return;
        }

        if (description.Length > 256)
        {
            _actionProblem = QualitySupport.Missing("description", UiText.T("A description may not exceed 256 characters."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<QualityReasonCode>("quality-reason-codes", new
        {
            code,
            description = description.Length == 0 ? null : description,
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _code = "";
        _description = "";
        _panel?.Close();
        _success = UiText.T("Reason code {0} added.", result.Value.Code);
        await LoadAsync();
    }

    private async Task ToggleReasonCodeAsync(QualityReasonCode reasonCode)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PutAsync<QualityReasonCode>(
            $"quality-reason-codes/{reasonCode.Id}",
            new { isActive = !reasonCode.IsActive },
            ifMatch: reasonCode.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var index = _reasonCodes.FindIndex(x => x.Id == reasonCode.Id);

        if (index >= 0)
        {
            _reasonCodes[index] = result.Value;
        }

        _success = result.Value.IsActive
            ? UiText.T("Reason code {0} reactivated.", result.Value.Code)
            : UiText.T("Reason code {0} deactivated.", result.Value.Code);
    }
}
