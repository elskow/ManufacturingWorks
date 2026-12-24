using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Settings;

public partial class InventorySettingsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public Guid? WarehouseId { get; set; }

    [Parameter] public Guid? LocationId { get; set; }

    [Parameter] public Guid? ItemFilterId { get; set; }

    [Parameter] public string OwnershipFilter { get; set; } = "owned";

    [Parameter] public Guid? OwnerPartyFilterId { get; set; }

    [Parameter] public int RefreshVersion { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public bool ScopeBusy { get; set; }

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<StorageLocation> Locations { get; set; } = [];

    [Parameter] public Dictionary<Guid, string> EntityLocationCodes { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> ConsignmentPartners { get; set; } = [];

    [Parameter] public bool CanUseConsignment { get; set; }

    [Parameter] public string EntityLabel { get; set; } = "";

    [Parameter] public string EntityCurrency { get; set; } = "";

    [Parameter] public string EntityTimeZone { get; set; } = "";

    [Parameter] public EventCallback<ApiProblem?> OnPageProblemChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> OnSuccessChanged { get; set; }

    [Parameter] public EventCallback OnRefreshAllRequested { get; set; }

    [Parameter] public EventCallback<(string FieldId, string Message)> OnScopeError { get; set; }

    [Parameter] public EventCallback OnFocusEntityScope { get; set; }

    [Parameter] public EventCallback OnRefreshValuationRequested { get; set; }

    [Parameter] public EventCallback<InventorySettings?> OnInventorySettingsChanged { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;



    private InventorySettings? _inventorySettings;
    private bool _settingsLoading;
    private bool _savingSettings;
    private string _settingsTransitDays = "";
    private string _settingsReservationDays = "";
    private string _settingsValuationMethod = "moving_average";

    private void SetPageProblem(ApiProblem? problem)
    {
        _ = OnPageProblemChanged.InvokeAsync(problem);
    }

    private void SetActionProblem(ApiProblem? problem)
    {
        _ = OnActionProblemChanged.InvokeAsync(problem);
    }

    private void SetSuccess(string? success)
    {
        _ = OnSuccessChanged.InvokeAsync(success);
    }

    private async Task RefreshAllViewsAsync() => await OnRefreshAllRequested.InvokeAsync();

    private readonly Dictionary<string, string> _fieldErrors = new(StringComparer.Ordinal);

    private string? FieldError(string fieldId) =>
        _fieldErrors.TryGetValue(fieldId, out var message) ? message : null;

    private string? FieldAriaInvalid(string fieldId) =>
        FieldError(fieldId) is null ? null : "true";

    private string? FieldAriaDescribedBy(string fieldId) =>
        FieldError(fieldId) is null ? null : $"{fieldId}-error";

    private async Task ShowFieldErrorAsync(string fieldId, string message)
    {
        _fieldErrors.Clear();

        if (fieldId.StartsWith("scope-", StringComparison.Ordinal))
        {
            await OnScopeError.InvokeAsync((fieldId, message));
            return;
        }

        _fieldErrors[fieldId] = message;

        await CircuitClosed.IgnoreInteropAsync(
            () => JS.InvokeVoidAsync("mwShell.focusById", fieldId).AsTask());
    }

    private void ClearFieldErrors() => _fieldErrors.Clear();

    private bool CanAdjust => Session.HasPermission("inventory.adjust.manage");

    private async Task LoadInventorySettingsAsync()
    {
        _inventorySettings = null;
        _ = OnInventorySettingsChanged.InvokeAsync(null);
        _settingsTransitDays = "";
        _settingsReservationDays = "";
        _settingsValuationMethod = "moving_average";

        if (EntityId is not { } entityId)
        {
            return;
        }

        _settingsLoading = true;
        var result = await Api.GetAsync<InventorySettings>($"inventory-settings?legalEntityId={entityId}");
        _settingsLoading = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        ApplyInventorySettings(result.Value);
    }

    private void ApplyInventorySettings(InventorySettings settings)
    {
        _inventorySettings = settings;
        _ = OnInventorySettingsChanged.InvokeAsync(settings);
        _settingsTransitDays = settings.TransitTimeoutDays.ToString(CultureInfo.InvariantCulture);
        _settingsReservationDays = settings.ReservationExpiryDays.ToString(CultureInfo.InvariantCulture);
        _settingsValuationMethod = string.IsNullOrWhiteSpace(settings.ValuationMethod)
            ? "moving_average"
            : settings.ValuationMethod;
    }

    private async Task SaveInventorySettingsAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);
        ClearFieldErrors();

        if (EntityId is not { } entityId || _inventorySettings is null || !CanAdjust)
        {
            return;
        }

        if (!int.TryParse(_settingsTransitDays.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var transit)
            || transit < 1 || transit > 365)
        {
            await ShowFieldErrorAsync("settings-transit", UiText.T("Enter a transit timeout between 1 and 365 days."));
            return;
        }

        if (!int.TryParse(_settingsReservationDays.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var reservationExpiry)
            || reservationExpiry < 1 || reservationExpiry > 365)
        {
            await ShowFieldErrorAsync("settings-reservation", UiText.T("Enter a reservation expiry between 1 and 365 days."));
            return;
        }

        var valuationMethod = _settingsValuationMethod is "fifo" or "standard_cost"
            ? _settingsValuationMethod
            : "moving_average";
        _savingSettings = true;
        var result = await Api.PutAsync<InventorySettings>("inventory-settings", new
        {
            legalEntityId = entityId,
            transitTimeoutDays = transit,
            reservationExpiryDays = reservationExpiry,
            valuationMethod,
        });
        _savingSettings = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);

            if (result.Problem?.Fields.TryGetValue("valuationMethod", out var valuationError) == true)
            {
                await ShowFieldErrorAsync("settings-valuation", valuationError);
            }

            return;
        }

        ApplyInventorySettings(result.Value);
        await RefreshValuationAsync();
        SetSuccess(UiText.T("Inventory settings saved for {0} (version {1}).", EntityLabel, result.Value.Version));
    }

    private static string TimestampZone(DateTimeOffset? value, string timeZone) =>
        Display.TimestampInZoneWithOffset(value, timeZone);

    private string? _loadedSignature;

    protected override async Task OnParametersSetAsync()
    {
        var signature = $"{ "${EntityId}|${CanAdjust}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;

        if (!CanAdjust)
        {
            _inventorySettings = null;
            _ = OnInventorySettingsChanged.InvokeAsync(null);
            _settingsTransitDays = "";
            _settingsReservationDays = "";
            return;
        }

        await LoadInventorySettingsAsync();
    }

    private async Task RefreshValuationAsync() => await OnRefreshValuationRequested.InvokeAsync();
}
