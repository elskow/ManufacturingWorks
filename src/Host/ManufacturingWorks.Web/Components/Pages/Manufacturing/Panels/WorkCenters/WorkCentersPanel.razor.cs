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
            _actionProblem = Missing("exceptions.date", "Choose the exception date.");
            return;
        }

        if (!TryMinutes(_calExceptionMinutes, out var minutes))
        {
            _actionProblem = Missing("exceptions.capacityMinutes", "Enter exception capacity minutes of zero or more.");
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
                _actionProblem = Missing("days.capacityMinutes", "Enter capacity minutes of zero or more for every weekday.");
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
            });

        _calBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = $"Calendar saved for {center.Code}.";
        _calendarCenter = null;
        await LoadCapacityAsync();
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
            0 => "Monday",
            1 => "Tuesday",
            2 => "Wednesday",
            3 => "Thursday",
            4 => "Friday",
            5 => "Saturday",
            _ => "Sunday",
        };

    private static bool TryMinutes(string raw, out decimal minutes) =>
        decimal.TryParse(raw.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out minutes)
        && minutes >= 0;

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
