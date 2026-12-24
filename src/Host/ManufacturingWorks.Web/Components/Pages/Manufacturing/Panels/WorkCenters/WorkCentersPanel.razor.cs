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

    private bool _canRoutingManage => Session.HasPermission("manufacturing.routing.manage");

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
    private WorkCenter? _calendarCenter;
    private string[] _calWeekdays = ["480", "480", "480", "480", "480", "0", "0"];
    private List<WorkCenterCalendarExceptionView> _calExceptions = [];
    private string _calExceptionDate = "";
    private string _calExceptionMinutes = "0";
    private string _calExceptionNote = "";
    private bool _calBusy;
    private string _capFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _capTo = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14).ToString("yyyy-MM-dd");
    private List<CapacityRow> _capacityRows = [];
    private bool _capacityLoaded;
    private string _tab = "overview";
    private bool _centerBusy;
    private WorkCenter? _editCenter;
    private string _editCode = "";
    private string _editName = "";
    private Guid? _editFacilityId;
    private bool _editBusy;
    private Guid? _editingRateId;
    private Guid? _loadWorkCenterId;
    private string _loadFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _loadTo = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14).ToString("yyyy-MM-dd");
    private WorkCenterCapacity? _loadCapacity;
    private WorkCenterCalendarRange? _loadCalendar;
    private bool _loadBusy;
    private ApiProblem? _loadProblem;

    private WorkCenter? LoadCenter =>
        _loadWorkCenterId is { } id ? _workCenters.FirstOrDefault(x => x.Id == id) : null;

    private bool IsLoadTab => _tab == "load";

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

    private async Task BeginCalendarAsync(WorkCenter center)
    {
        _calendarCenter = center;
        _actionProblem = null;
        _success = null;
        _calWeekdays = ["480", "480", "480", "480", "480", "0", "0"];
        _calExceptions = [];
        _calBusy = true;

        var result = await Api.GetAsync<WorkCenterCalendarRange>($"work-centers/{center.Id}/calendar");

        _calBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        foreach (var day in result.Value.Days ?? [])
        {
            if (day.DayOfWeek is >= 1 and <= 7)
            {
                _calWeekdays[day.DayOfWeek - 1] = day.CapacityMinutes.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        _calExceptions = (result.Value.Exceptions ?? []).ToList();
    }

    private void CancelCalendar()
    {
        _calendarCenter = null;
        _actionProblem = null;
    }

    private void AddCalendarException()
    {
        _actionProblem = null;

        if (!DateOnly.TryParseExact(_calExceptionDate.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
        {
            _actionProblem = Missing("exceptions.date", UiText.T("Choose the exception date."));
            return;
        }

        if (!TryMinutes(_calExceptionMinutes, out var minutes))
        {
            _actionProblem = Missing("exceptions.capacityMinutes", UiText.T("Enter exception capacity minutes of zero or more."));
            return;
        }

        _calExceptions = _calExceptions
            .Where(x => x.Date != date)
            .Append(new WorkCenterCalendarExceptionView(date, minutes, string.IsNullOrWhiteSpace(_calExceptionNote) ? null : _calExceptionNote.Trim()))
            .OrderBy(x => x.Date)
            .ToList();
        _calExceptionDate = "";
        _calExceptionMinutes = "0";
        _calExceptionNote = "";
    }

    private void RemoveCalendarException(DateOnly date)
    {
        _calExceptions = _calExceptions.Where(x => x.Date != date).ToList();
    }

    private async Task SaveCalendarAsync()
    {
        if (_calendarCenter is not { } center)
        {
            return;
        }

        _actionProblem = null;
        var days = new List<object>();

        for (var index = 0; index < 7; index++)
        {
            if (!TryMinutes(_calWeekdays[index], out var minutes))
            {
                _actionProblem = Missing("days.capacityMinutes", UiText.T("Enter capacity minutes of zero or more for every weekday."));
                return;
            }

            days.Add(new { dayOfWeek = index + 1, capacityMinutes = minutes });
        }

        _calBusy = true;

        var result = await Api.PutAsync<WorkCenterCalendar>(
            $"work-centers/{center.Id}/calendar",
            new
            {
                days,
                exceptions = _calExceptions.Select(x => new
                {
                    date = x.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    capacityMinutes = x.CapacityMinutes,
                    note = x.Note,
                }).ToList(),
            },
            ifMatch: center.Version);

        _calBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Calendar saved for {0}.", center.Code);
        _calendarCenter = null;
        await LoadAsync();
        if (IsLoadTab)
        {
            await LoadWorkCenterCapacityAsync();
        }
        else
        {
            await LoadCapacityAsync();
        }
    }

    private async Task LoadCapacityAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAsync<CapacityReport>($"capacity?legalEntityId={entityId}&from={_capFrom}&to={_capTo}");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _capacityRows = result.Value.Rows.ToList();
        _capacityLoaded = true;
    }

    private static string WeekdayLabel(int index) =>
        index switch
        {
            0 => UiText.T("Monday"),
            1 => UiText.T("Tuesday"),
            2 => UiText.T("Wednesday"),
            3 => UiText.T("Thursday"),
            4 => UiText.T("Friday"),
            5 => UiText.T("Saturday"),
            _ => UiText.T("Sunday"),
        };

    private static bool TryMinutes(string raw, out decimal minutes) =>
        decimal.TryParse(raw.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out minutes)
        && minutes >= 0;

    private async Task WorkCenterCreatedAsync(WorkCenter center)
    {
        _success = UiText.T("Work center {0} created.", center.Code);
        _actionProblem = null;
        await LoadAsync();
    }

    private void SetTab(string tab)
    {
        _tab = tab;
        _actionProblem = null;
        _success = null;
    }

    private void BeginEdit(WorkCenter center)
    {
        _editCenter = center;
        _editCode = center.Code;
        _editName = center.Name;
        _editFacilityId = center.FacilityId;
        _actionProblem = null;
        _success = null;
    }

    private void CancelEdit()
    {
        _editCenter = null;
        _editCode = "";
        _editName = "";
        _editFacilityId = null;
    }

    private async Task SaveEditAsync()
    {
        if (_editCenter is not { } center)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_editCode) || string.IsNullOrWhiteSpace(_editName) || _editFacilityId is null)
        {
            _actionProblem = Missing("code", UiText.T("Give the work center a code, a name, and a facility."));
            return;
        }

        _editBusy = true;
        _actionProblem = null;

        var result = await Api.PutAsync<WorkCenter>(
            $"work-centers/{center.Id}",
            new
            {
                code = _editCode.Trim().ToUpperInvariant(),
                name = _editName.Trim(),
                facilityId = _editFacilityId,
            },
            ifMatch: center.Version);

        _editBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Work center {0} updated.", result.Value.Code);
        _editCenter = null;
        await LoadAsync();
    }

    private async Task SetCenterActiveAsync(WorkCenter center, bool activate)
    {
        _centerBusy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.PostAsync<WorkCenter>(
            $"work-centers/{center.Id}/{(activate ? "reactivate" : "deactivate")}",
            new { },
            ifMatch: center.Version);

        _centerBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = activate
            ? UiText.T("Work center {0} reactivated.", result.Value.Code)
            : UiText.T("Work center {0} deactivated.", result.Value.Code);
        await LoadAsync();
    }

    private async Task DeleteCenterAsync(WorkCenter center)
    {
        _centerBusy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.DeleteAsync($"work-centers/{center.Id}", ifMatch: center.Version);

        _centerBusy = false;

        if (!result.Ok)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Work center {0} deleted.", center.Code);
        if (_editCenter?.Id == center.Id)
        {
            CancelEdit();
        }

        await LoadAsync();
    }

    private async Task DeleteRateAsync(WorkCenter center, WorkCenterRate rate)
    {
        _centerBusy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.DeleteAsync(
            $"work-centers/{center.Id}/rates/{rate.Id}",
            ifMatch: center.Version);

        _centerBusy = false;

        if (!result.Ok)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Rate effective {0} removed from {1}.", rate.EffectiveFrom.ToString("yyyy-MM-dd"), center.Code);
        await LoadAsync();
    }

    private void SelectLoadCenter(ChangeEventArgs args)
    {
        _loadWorkCenterId = Guid.TryParse(args.Value?.ToString(), out var id) ? id : null;
        _loadCapacity = null;
        _loadCalendar = null;
        _loadProblem = null;
    }

    private async Task LoadWorkCenterCapacityAsync()
    {
        if (LoadCenter is not { } center)
        {
            _loadProblem = Missing("workCenterId", UiText.T("Choose a work center to inspect its capacity."));
            return;
        }

        _loadBusy = true;
        _loadProblem = null;

        var capacity = await Api.GetAsync<WorkCenterCapacity>(
            $"work-centers/{center.Id}/capacity?from={_loadFrom}&to={_loadTo}");

        if (!capacity.Ok || capacity.Value is null)
        {
            _loadBusy = false;
            _loadCapacity = null;
            _loadProblem = ManufacturingProblems.Humanize(capacity.Problem);
            return;
        }

        var calendar = await Api.GetAsync<WorkCenterCalendarRange>(
            $"work-centers/{center.Id}/calendar?from={_loadFrom}&to={_loadTo}");

        _loadBusy = false;

        if (!calendar.Ok || calendar.Value is null)
        {
            _loadCapacity = capacity.Value;
            _loadCalendar = null;
            _loadProblem = ManufacturingProblems.Humanize(calendar.Problem);
            return;
        }

        _loadCapacity = capacity.Value;
        _loadCalendar = calendar.Value;
    }

    private WorkCenterLoadDay? LoadFor(DateOnly date) =>
        _loadCapacity?.Loads.FirstOrDefault(x => x.Date == date);

    private static string SourceLabel(string source) => source switch
    {
        "weekly" => UiText.T("Weekly"),
        "exception" => UiText.T("Exception"),
        _ => UiText.T("Closed"),
    };

    private void BeginRate(WorkCenter center)
    {
        var latest = center.Rates.OrderByDescending(rate => rate.EffectiveFrom).FirstOrDefault();
        _rateCenter = center;
        _editingRateId = null;
        _rateLabor = latest is null ? "" : latest.LaborRatePerHour.AmountValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        _rateMachine = latest is null ? "" : latest.MachineRatePerHour.AmountValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        _rateOverhead = latest?.OverheadPercentage ?? "0";
        _rateFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
        _rateTo = "";
        _actionProblem = null;
        _success = null;
    }

    private void BeginEditRate(WorkCenter center, WorkCenterRate rate)
    {
        _rateCenter = center;
        _editingRateId = rate.Id;
        _rateLabor = rate.LaborRatePerHour.AmountValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        _rateMachine = rate.MachineRatePerHour.AmountValue.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        _rateOverhead = rate.OverheadPercentage;
        _rateFrom = rate.EffectiveFrom.ToString("yyyy-MM-dd");
        _rateTo = rate.EffectiveTo?.ToString("yyyy-MM-dd") ?? "";
        _actionProblem = null;
        _success = null;
    }

    private void CancelRate()
    {
        _rateCenter = null;
        _editingRateId = null;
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
            _actionProblem = Missing("rate", UiText.T("Enter non-negative labor and machine rates per hour."));
            return;
        }

        if (!decimal.TryParse(_rateOverhead.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var overhead)
            || overhead < 0 || overhead > 100)
        {
            _actionProblem = Missing("overheadPercentage", UiText.T("Enter overhead as a percentage between 0 and 100."));
            return;
        }

        if (!DateOnly.TryParseExact(_rateFrom, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var effectiveFrom))
        {
            _actionProblem = Missing("effectiveFrom", UiText.T("Choose the date this rate takes effect."));
            return;
        }

        string? effectiveTo = null;

        if (!string.IsNullOrWhiteSpace(_rateTo))
        {
            if (!DateOnly.TryParseExact(_rateTo, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedTo))
            {
                _actionProblem = Missing("effectiveTo", UiText.T("Enter the effective-to date as yyyy-MM-dd or leave it blank."));
                return;
            }

            if (parsedTo < effectiveFrom)
            {
                _actionProblem = Missing("effectiveTo", UiText.T("Effective-to must be on or after effective-from."));
                return;
            }

            effectiveTo = parsedTo.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        var currency = string.IsNullOrWhiteSpace(Currency)
            ? center.Rates.FirstOrDefault()?.LaborRatePerHour.Currency ?? ""
            : Currency;

        _rateBusy = true;

        var payload = new
        {
            laborRatePerHour = new { amount = labor, currency },
            machineRatePerHour = new { amount = machine, currency },
            overheadPercentage = overhead.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
            effectiveFrom = _rateFrom,
            effectiveTo,
        };
        var result = _editingRateId is { } rateId
            ? await Api.PutAsync<WorkCenter>(
                $"work-centers/{center.Id}/rates/{rateId}",
                payload,
                ifMatch: center.Version)
            : await Api.PostAsync<WorkCenter>(
                $"work-centers/{center.Id}/rates",
                payload,
                ifMatch: center.Version);

        _rateBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        var updatedCenter = result.Value;
        var editing = _editingRateId is not null;
        _rateCenter = null;
        _editingRateId = null;
        _success = editing
            ? UiText.T("Rate effective {0} updated on {1}.", _rateFrom, updatedCenter.Code)
            : UiText.T("Rate effective {0} added to {1}.", _rateFrom, updatedCenter.Code);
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
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private string FacilityCode(Guid facilityId) =>
        _facilities.FirstOrDefault(x => x.Id == facilityId)?.Code ?? ShortId(facilityId);

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string OverheadText(string percentage) =>
        decimal.TryParse(percentage, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? $"{value:0.##}%"
            : percentage;
}
