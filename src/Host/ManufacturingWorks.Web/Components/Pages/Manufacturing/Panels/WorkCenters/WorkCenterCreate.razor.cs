using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.WorkCenters;

public partial class WorkCenterCreate
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter, EditorRequired] public IEnumerable<Facility> Facilities { get; set; } = [];

    [Parameter] public EventCallback<WorkCenter> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

    private ApiProblem? _problem;
    private bool _busy;
    private string _code = "";
    private string _name = "";
    private Guid? _facilityId;
    private string _laborRate = "";
    private string _machineRate = "";
    private string _overhead = "0";
    private string _effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task CreateAsync()
    {
        _problem = null;

        if (_facilityId is null)
        {
            _problem = Missing("facilityId", UiText.T("Choose the facility this work center belongs to."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_code) || string.IsNullOrWhiteSpace(_name))
        {
            _problem = Missing("code", UiText.T("Give the work center a code and a name."));
            return;
        }

        if (!TryMoney(_laborRate, out var labor) || !TryMoney(_machineRate, out var machine))
        {
            _problem = Missing("rate", UiText.T("Enter labor and machine rates per hour."));
            return;
        }

        if (!decimal.TryParse(_overhead.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var overhead)
            || overhead < 0 || overhead > 100)
        {
            _problem = Missing("overheadPercentage", UiText.T("Enter overhead as a percentage between 0 and 100."));
            return;
        }

        if (!DateOnly.TryParseExact(_effectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
        {
            _problem = Missing("effectiveFrom", UiText.T("Choose the date this rate takes effect."));
            return;
        }

        _busy = true;

        var created = await Api.PostAsync<WorkCenter>(
            "work-centers",
            new
            {
                legalEntityId = EntityId,
                facilityId = _facilityId,
                code = _code.Trim().ToUpperInvariant(),
                name = _name.Trim()
            });

        if (!created.Ok || created.Value is null)
        {
            _busy = false;
            _problem = ManufacturingProblems.Humanize(created.Problem);
            return;
        }

        var rated = await Api.PostAsync<WorkCenter>(
            $"work-centers/{created.Value.Id}/rates",
            new
            {
                laborRatePerHour = new { amount = labor, currency = Currency },
                machineRatePerHour = new { amount = machine, currency = Currency },
                overheadPercentage = overhead.ToString("0.0000", CultureInfo.InvariantCulture),
                effectiveFrom = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            },
            ifMatch: created.Value.Version);

        _busy = false;

        if (!rated.Ok || rated.Value is null)
        {
            _problem = ManufacturingProblems.Humanize(rated.Problem);
            await OnCreated.InvokeAsync(created.Value);
            return;
        }

        _code = "";
        _name = "";
        _facilityId = null;
        _laborRate = "";
        _machineRate = "";
        _overhead = "0";
        await OnCreated.InvokeAsync(rated.Value);
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "create-work-center");
    }

    private static bool TryMoney(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return false;
        }

        formatted = value.ToString("0.0000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
