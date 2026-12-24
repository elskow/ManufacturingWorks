using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Equipment;

public partial class EquipmentPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private Guid? _loadedEntityId;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _formProblem;
    private string? _success;
    private List<MeasurementEquipment> _equipment = [];
    private string _statusFilter = "";
    private bool _overdueOnly;
    private string _search = "";
    private string? _formMode;
    private MeasurementEquipment? _selected;
    private string _code = "";
    private string _name = "";
    private string _serialNumber = "";
    private string _location = "";
    private string _intervalDays = "30";
    private string _status = "active";
    private string _calibrationResult = "passed";
    private string _performedAt = "";
    private string _certificateReference = "";
    private string _notes = "";
    private string _nextDueAt = "";
    private bool _returnToService;
    private List<CalibrationRecord> _history = [];
    private bool _historyLoading;

    private bool _canManage => Session.HasPermission("quality.equipment.manage");

    private bool _canReturnToService =>
        Session.HasPermission("quality.equipment.manage")
        && Session.HasPermission("quality.plan.manage");

    private List<MeasurementEquipment> FilteredEquipment
    {
        get
        {
            var query = _search.Trim();

            if (query.Length == 0)
            {
                return _equipment;
            }

            return _equipment
                .Where(equipment => equipment.Code.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || equipment.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (equipment.SerialNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (equipment.Location?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || Display.Label(equipment.Status).Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId == _loadedEntityId)
        {
            return;
        }

        _loadedEntityId = EntityId;
        _loading = true;
        _pageProblem = null;
        _actionProblem = null;
        _formProblem = null;
        _success = null;
        _formMode = null;
        _selected = null;
        _equipment = [];
        _history = [];
        _statusFilter = "";
        _overdueOnly = false;
        _search = "";

        if (EntityId is not null)
        {
            await LoadAsync();
        }

        _loading = false;
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            _equipment = [];
            return;
        }

        var query = $"quality/equipment?legalEntityId={entityId}";

        if (!string.IsNullOrWhiteSpace(_statusFilter))
        {
            query += $"&status={Uri.EscapeDataString(_statusFilter)}";
        }

        if (_overdueOnly)
        {
            query += "&overdueOnly=true";
        }

        var result = await Api.GetAllAsync<MeasurementEquipment>(query);

        if (EntityId != entityId)
        {
            return;
        }

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            _equipment = [];
            return;
        }

        _pageProblem = null;
        _equipment = result.Value;
    }

    private async Task ReloadAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _pageProblem = null;

        try
        {
            await LoadAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    private void StartCreate()
    {
        _selected = null;
        _formMode = "create";
        _formProblem = null;
        _actionProblem = null;
        _success = null;
        _code = "";
        _name = "";
        _serialNumber = "";
        _location = "";
        _intervalDays = "30";
        _status = "active";
    }

    private void StartEdit(MeasurementEquipment equipment)
    {
        _selected = equipment;
        _formMode = "edit";
        _formProblem = null;
        _actionProblem = null;
        _success = null;
        _name = equipment.Name;
        _location = equipment.Location ?? "";
        _intervalDays = equipment.CalibrationIntervalDays.ToString(CultureInfo.InvariantCulture);
        _status = equipment.Status;
    }

    private void StartCalibrate(MeasurementEquipment equipment)
    {
        _selected = equipment;
        _formMode = "calibrate";
        _formProblem = null;
        _actionProblem = null;
        _success = null;
        _calibrationResult = "passed";
        _performedAt = "";
        _certificateReference = "";
        _notes = "";
        _nextDueAt = "";
        _returnToService = false;
    }

    private async Task OpenHistoryAsync(MeasurementEquipment equipment)
    {
        _selected = equipment;
        _formMode = "history";
        _formProblem = null;
        _actionProblem = null;
        _success = null;
        _history = [];
        _historyLoading = true;

        var result = await Api.GetAllAsync<CalibrationRecord>(
            $"quality/equipment/{equipment.Id}/calibrations");

        if (_selected?.Id != equipment.Id)
        {
            return;
        }

        _historyLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _history = result.Value
            .OrderByDescending(x => x.PerformedAt)
            .ThenByDescending(x => x.CreatedAt)
            .ToList();
    }

    private void CloseForm()
    {
        if (_busy)
        {
            return;
        }

        _formMode = null;
        _selected = null;
        _formProblem = null;
        _history = [];
        _historyLoading = false;
    }

    private async Task SubmitAsync()
    {
        if (_busy)
        {
            return;
        }

        _formProblem = null;

        switch (_formMode)
        {
            case "create":
                await CreateAsync();
                break;
            case "edit":
                await EditAsync();
                break;
            case "calibrate":
                await CalibrateAsync();
                break;
        }
    }

    private async Task CreateAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        if (!TryInterval(out var intervalDays))
        {
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<MeasurementEquipment>(
            "quality/equipment",
            new
            {
                legalEntityId = entityId,
                code = _code.Trim(),
                name = _name.Trim(),
                serialNumber = string.IsNullOrWhiteSpace(_serialNumber) ? null : _serialNumber.Trim(),
                location = string.IsNullOrWhiteSpace(_location) ? null : _location.Trim(),
                calibrationIntervalDays = intervalDays,
            });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _formMode = null;
        _success = UiText.T("Measuring equipment {0} created.", result.Value.Code);
        await LoadAsync();
    }

    private async Task EditAsync()
    {
        if (_selected is not { } equipment)
        {
            return;
        }

        if (!TryInterval(out var intervalDays))
        {
            return;
        }

        _busy = true;
        var result = await Api.PutAsync<MeasurementEquipment>(
            $"quality/equipment/{equipment.Id}",
            new
            {
                name = _name.Trim(),
                location = _location.Trim(),
                calibrationIntervalDays = intervalDays,
                status = _status,
            },
            ifMatch: equipment.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _formMode = null;
        _success = UiText.T("Measuring equipment {0} updated.", result.Value.Code);
        await LoadAsync();
    }

    private async Task CalibrateAsync()
    {
        if (_selected is not { } equipment)
        {
            return;
        }

        DateTimeOffset? performedAt = null;
        DateTimeOffset? nextDueAt = null;

        if (!string.IsNullOrWhiteSpace(_performedAt))
        {
            if (!TryUtcTimestamp(_performedAt, out var parsedPerformedAt))
            {
                _formProblem = QualitySupport.Missing("performedAt", UiText.T("Enter a valid calibration time."));
                return;
            }

            performedAt = parsedPerformedAt;
        }

        if (!string.IsNullOrWhiteSpace(_nextDueAt))
        {
            if (!TryUtcTimestamp(_nextDueAt, out var parsedNextDueAt))
            {
                _formProblem = QualitySupport.Missing("nextDueAt", UiText.T("Enter a valid next-due time."));
                return;
            }

            nextDueAt = parsedNextDueAt;
        }

        _busy = true;
        var response = await Api.PostAsync<CalibrationRecord>(
            $"quality/equipment/{equipment.Id}/calibrations",
            new
            {
                performedAt,
                result = _calibrationResult,
                certificateReference = string.IsNullOrWhiteSpace(_certificateReference) ? null : _certificateReference.Trim(),
                notes = string.IsNullOrWhiteSpace(_notes) ? null : _notes.Trim(),
                nextDueAt,
                returnToService = _canReturnToService && _returnToService,
            },
            ifMatch: equipment.Version);
        _busy = false;

        if (!response.Ok || response.Value is null)
        {
            _formProblem = response.Problem;
            return;
        }

        _formMode = null;
        _success = UiText.T("Calibration recorded as {0} for {1}.", Display.Label(response.Value.Result).ToLowerInvariant(), equipment.Code);
        await LoadAsync();
    }

    private bool TryInterval(out int intervalDays)
    {
        if (int.TryParse(_intervalDays.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out intervalDays)
            && intervalDays is >= 1 and <= 36500)
        {
            return true;
        }

        _formProblem = QualitySupport.Missing("calibrationIntervalDays", UiText.T("Enter a whole number of days between 1 and 36500."));
        return false;
    }

    private static bool TryUtcTimestamp(string raw, out DateTimeOffset value) =>
        DateTimeOffset.TryParse(
            raw.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out value);
}
