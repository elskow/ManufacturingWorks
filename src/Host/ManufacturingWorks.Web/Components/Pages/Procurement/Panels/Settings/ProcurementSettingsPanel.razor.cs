using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Settings;

public partial class ProcurementSettingsPanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private bool _loading;
    private bool _saving;
    private ProcurementSettings? _settings;
    private string _priceTolerance = "0.0000";
    private string _quantityTolerance = "0.000000";
    private string _overReceiptTolerancePercent = "0.0000";

    private bool _canManage => Session.HasPermission("procurement.match.override");

    protected override async Task OnInitializedAsync()
    {
        if (_canManage)
        {
            await LoadAsync();
        }
    }

    private async Task LoadAsync()
    {
        _pageProblem = null;
        _loading = true;

        var result = await Api.GetAsync<ProcurementSettings>($"procurement/settings?legalEntityId={EntityId}");

        _loading = false;

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        ApplySettings(result.Value);
    }

    private void ApplySettings(ProcurementSettings settings)
    {
        _settings = settings;
        _priceTolerance = settings.PriceTolerance.ToString("0.0000", CultureInfo.InvariantCulture);
        _quantityTolerance = settings.QuantityTolerance.ToString("0.000000", CultureInfo.InvariantCulture);
        _overReceiptTolerancePercent = settings.OverReceiptTolerancePercent.ToString("0.0000", CultureInfo.InvariantCulture);
    }

    private async Task SaveAsync()
    {
        _actionProblem = null;
        _success = null;

        if (!TryTolerance(_priceTolerance, 4, out var priceTolerance))
        {
            _actionProblem = Missing("priceTolerance", UiText.T("Enter a non-negative price tolerance with at most four decimal places."));
            return;
        }

        if (!TryTolerance(_quantityTolerance, 6, out var quantityTolerance))
        {
            _actionProblem = Missing("quantityTolerance", UiText.T("Enter a non-negative quantity tolerance with at most six decimal places."));
            return;
        }

        if (!TryTolerance(_overReceiptTolerancePercent, 4, out var overReceiptTolerancePercent)
            || overReceiptTolerancePercent > 100m)
        {
            _actionProblem = Missing("overReceiptTolerancePercent", UiText.T("Enter an over-receipt tolerance from 0 to 100 with at most four decimal places."));
            return;
        }

        _saving = true;

        var result = await Api.PutAsync<ProcurementSettings>(
            "procurement/settings",
            new
            {
                legalEntityId = EntityId,
                priceTolerance,
                quantityTolerance,
                overReceiptTolerancePercent,
            });

        _saving = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        ApplySettings(result.Value);
        _success = UiText.T("Procurement settings saved (version {0}).", result.Value.Version);
    }

    private static bool TryTolerance(string raw, int decimals, out decimal value)
    {
        value = 0m;

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            || parsed < 0)
        {
            return false;
        }

        if (decimal.Round(parsed, decimals) != parsed)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
