using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.WorkCenters;

public partial class WorkCentersPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _canDefinitionManage => Session.HasPermission("manufacturing.definition.manage");

    private IEnumerable<Facility> FacilitiesForEntity =>
        _facilities.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code);

    private bool _loading;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<WorkCenter> _workCenters = [];
    private List<Facility> _facilities = [];
    private Guid? _loadedEntityId;
    private WorkCenter? _rateCenter;
    private string _rateLabor = "";
    private string _rateMachine = "";
    private string _rateOverhead = "0";
    private string _rateFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _rateTo = "";
    private bool _rateBusy;

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId == _loadedEntityId)
        {
            return;
        }

        _loadedEntityId = EntityId;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _pageProblem = null;
        _workCenters = [];
        _facilities = [];

        if (EntityId is not { } entityId)
        {
            _loading = false;
            return;
        }

        var centers = await Api.GetAllAsync<WorkCenter>($"work-centers?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!centers.Ok || centers.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(centers.Problem);
            _loading = false;
            return;
        }

        var facilities = await Api.GetAllAsync<Facility>("facilities");

        if (EntityId != entityId)
        {
            return;
        }

        if (!facilities.Ok || facilities.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(facilities.Problem);
            _loading = false;
            return;
        }

        _workCenters = centers.Value;
        _facilities = facilities.Value;
        _loading = false;
    }

    private async Task WorkCenterCreatedAsync(WorkCenter center)
    {
        _success = $"Work center {center.Code} created.";
        _actionProblem = null;
        await LoadAsync();
    }

    private void BeginRate(WorkCenter center)
    {
        var latest = center.Rates.OrderByDescending(rate => rate.EffectiveFrom).FirstOrDefault();
        _rateCenter = center;
        _rateLabor = latest is null ? "" : latest.LaborRatePerHour.AmountValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        _rateMachine = latest is null ? "" : latest.MachineRatePerHour.AmountValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        _rateOverhead = latest?.OverheadPercentage ?? "0";
        _rateFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
        _rateTo = "";
        _actionProblem = null;
        _success = null;
    }

    private void CancelRate()
    {
        _rateCenter = null;
        _actionProblem = null;
    }

    private async Task SaveRateAsync()
    {
        if (_rateCenter is not { } center)
        {
            return;
        }

        _actionProblem = null;

        if (!TryMoney(_rateLabor, out var labor) || !TryMoney(_rateMachine, out var machine))
        {
            _actionProblem = Missing("rate", "Enter non-negative labor and machine rates per hour.");
            return;
        }

        if (!decimal.TryParse(_rateOverhead.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var overhead)
            || overhead < 0 || overhead > 100)
        {
            _actionProblem = Missing("overheadPercentage", "Enter overhead as a percentage between 0 and 100.");
            return;
        }

        if (!DateOnly.TryParseExact(_rateFrom, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var effectiveFrom))
        {
            _actionProblem = Missing("effectiveFrom", "Choose the date this rate takes effect.");
            return;
        }

        string? effectiveTo = null;

        if (!string.IsNullOrWhiteSpace(_rateTo))
        {
            if (!DateOnly.TryParseExact(_rateTo, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedTo))
            {
                _actionProblem = Missing("effectiveTo", "Enter the effective-to date as yyyy-MM-dd or leave it blank.");
                return;
            }

            if (parsedTo < effectiveFrom)
            {
                _actionProblem = Missing("effectiveTo", "Effective-to must be on or after effective-from.");
                return;
            }

            effectiveTo = parsedTo.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        var currency = string.IsNullOrWhiteSpace(Currency)
            ? center.Rates.FirstOrDefault()?.LaborRatePerHour.Currency ?? ""
            : Currency;

        _rateBusy = true;

        var result = await Api.PostAsync<WorkCenter>(
            $"work-centers/{center.Id}/rates",
            new
            {
                laborRatePerHour = new { amount = labor, currency },
                machineRatePerHour = new { amount = machine, currency },
                overheadPercentage = overhead.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                effectiveFrom = _rateFrom,
                effectiveTo,
            },
            ifMatch: center.Version);

        _rateBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        var updatedCenter = result.Value;
        _rateCenter = null;
        _success = $"Rate effective {_rateFrom} added to {updatedCenter.Code}.";
        await LoadAsync();
        _workCenters = _workCenters
            .Select(centerItem => centerItem.Id == updatedCenter.Id ? updatedCenter : centerItem)
            .ToList();
    }

    private static bool TryMoney(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return false;
        }

        formatted = value.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = "Required." });

    private string FacilityCode(Guid facilityId) =>
        _facilities.FirstOrDefault(x => x.Id == facilityId)?.Code ?? ShortId(facilityId);

    private static string ShortId(Guid? id) =>
        id is null ? "None" : id.Value.ToString()[..8];

    private static string OverheadText(string percentage) =>
        decimal.TryParse(percentage, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? $"{value:0.##}%"
            : percentage;
}
