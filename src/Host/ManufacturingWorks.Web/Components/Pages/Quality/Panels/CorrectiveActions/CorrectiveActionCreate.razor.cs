using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.CorrectiveActions;

public partial class CorrectiveActionCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public IReadOnlyList<Membership> Members { get; set; } = [];

    [Parameter] public IReadOnlyList<Nonconformance> Nonconformances { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public Guid? DefaultOwnerId { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Parameter] public bool Compact { get; set; }

    [Parameter] public EventCallback<CorrectiveAction> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private CreatePanel? _panel;
    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _capaOwnerId;
    private string _capaDueDate = "";
    private Guid? _capaNonconformanceId;
    private string _capaRootCause = "";
    private string _capaActionTaken = "";

    protected override void OnParametersSet()
    {
        if (_capaOwnerId is null && DefaultOwnerId is { } ownerId)
        {
            _capaOwnerId = ownerId;
        }

        if (string.IsNullOrWhiteSpace(_capaDueDate))
        {
            _capaDueDate = QualitySupport.Today(Timezone, 14);
        }
    }

    public void Close() => _panel?.Close();

    private async Task CreateCorrectiveActionAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_capaOwnerId is null || _capaNonconformanceId is null)
        {
            _problem = QualitySupport.Missing("ownerId", UiText.T("Choose an owner and a nonconformance."));
            return;
        }

        if (!QualitySupport.TryDate(_capaDueDate, out var dueDate))
        {
            _problem = QualitySupport.Missing("dueDate", UiText.T("Enter the due date as yyyy-MM-dd."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<CorrectiveAction>("corrective-actions", new
        {
            legalEntityId = entityId,
            ownerId = _capaOwnerId,
            dueDate,
            rootCause = string.IsNullOrWhiteSpace(_capaRootCause) ? null : _capaRootCause.Trim(),
            actionTaken = string.IsNullOrWhiteSpace(_capaActionTaken) ? null : _capaActionTaken.Trim(),
            nonconformanceIds = new[] { _capaNonconformanceId },
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _capaNonconformanceId = null;
        _capaRootCause = "";
        _capaActionTaken = "";
        _capaDueDate = QualitySupport.Today(Timezone, 14);
        await OnCreated.InvokeAsync(result.Value);
    }
}
