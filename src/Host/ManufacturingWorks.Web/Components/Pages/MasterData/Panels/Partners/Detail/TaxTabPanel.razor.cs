using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using ManufacturingWorks.Web;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Components.Layout;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData.Panels.Partners.Detail;

public partial class TaxTabPanel
{
    [Parameter] public BusinessPartner? Selected { get; set; }

    [Parameter] public IReadOnlyList<TaxRegistration> Taxes { get; set; } = [];

    [Parameter] public bool CanManage { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback OnReloadRequested { get; set; }

    private bool _busy;
    private IReadOnlyList<TaxRegistration> _taxes = [];

    private async Task SetActionProblemAsync(ApiProblem? problem) =>
        await ActionProblemChanged.InvokeAsync(problem);

    private async Task SetSuccessAsync(string? success) =>
        await SuccessChanged.InvokeAsync(success);

    private async Task ClearParentAlertsAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
    }

    protected override void OnParametersSet() =>
        _taxes = Taxes;

    private async Task ReloadAsync() =>
        await OnReloadRequested.InvokeAsync();
    private string _taxCountry = "";
    private string _taxType = "VAT";
    private string _taxNumber = "";

    private bool _showInactiveTaxes;
    private Guid? _editingTaxId;
    private string _editTaxCountry = "";
    private string _editTaxType = "VAT";
    private string _editTaxNumber = "";
    private bool _editTaxActive = true;
    private IEnumerable<TaxRegistration> VisibleTaxes =>
        _taxes.Where(x => _showInactiveTaxes || x.IsActive);
    private async Task AddTaxRegistrationAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        if (_taxCountry.Trim().Length != 2
            || string.IsNullOrWhiteSpace(_taxType)
            || string.IsNullOrWhiteSpace(_taxNumber))
        {
            await SetActionProblemAsync(Missing("tax", UiText.T("A tax registration needs a two-letter country code, tax type, and number.")));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<TaxRegistration>(
            $"business-partners/{selected.Id}/tax-registrations",
            new
            {
                countryCode = _taxCountry.Trim().ToUpperInvariant(),
                taxType = _taxType,
                number = _taxNumber.Trim().ToUpperInvariant(),
            },
            idempotencyKey: NewKey("partner_tax"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Tax registration stored."));
        _taxCountry = "";
        _taxNumber = "";
        await ReloadAsync();
    }
    private void ResetTaxEdit()
    {
        _editingTaxId = null;
        _editTaxCountry = "";
        _editTaxType = "VAT";
        _editTaxNumber = "";
        _editTaxActive = true;
    }
    private async Task StartEditTaxAsync(TaxRegistration tax)
    {
        await ClearParentAlertsAsync();
        _editingTaxId = tax.Id;
        _editTaxCountry = tax.CountryCode;
        _editTaxType = tax.TaxType;
        _editTaxNumber = tax.Number;
        _editTaxActive = tax.IsActive;
    }
    private async Task CancelEditTaxAsync()
    {
        ResetTaxEdit();
        await SetActionProblemAsync(null);
    }
    private async Task SaveTaxRegistrationAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected || _editingTaxId is not { } registrationId)
        {
            return;
        }

        var existing = _taxes.FirstOrDefault(x => x.Id == registrationId);

        if (existing is null)
        {
            ResetTaxEdit();
            return;
        }

        if (_editTaxCountry.Trim().Length != 2
            || string.IsNullOrWhiteSpace(_editTaxType)
            || string.IsNullOrWhiteSpace(_editTaxNumber))
        {
            await SetActionProblemAsync(Missing("tax", UiText.T("A tax registration needs a two-letter country code, tax type, and number.")));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<TaxRegistration>(
            $"business-partners/{selected.Id}/tax-registrations/{registrationId}",
            new
            {
                countryCode = _editTaxCountry.Trim().ToUpperInvariant(),
                taxType = _editTaxType,
                number = _editTaxNumber.Trim().ToUpperInvariant(),
                isActive = _editTaxActive,
            },
            existing.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Tax registration updated."));
        ResetTaxEdit();
        await ReloadAsync();
    }
    private async Task DeactivateTaxRegistrationAsync(TaxRegistration tax)
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<TaxRegistration>(
            $"business-partners/{selected.Id}/tax-registrations/{tax.Id}/deactivate",
            new { },
            ifMatch: tax.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Tax registration deactivated."));

        if (_editingTaxId == tax.Id)
        {
            ResetTaxEdit();
        }

        await ReloadAsync();
    }
    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";
    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
