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

public partial class AddressesTabPanel
{
    [Parameter] public BusinessPartner? Selected { get; set; }

    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public IReadOnlyList<PartnerAddress> Addresses { get; set; } = [];

    [Parameter] public bool CanManage { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback OnReloadRequested { get; set; }

    private bool _busy;
    private IReadOnlyList<PartnerAddress> _addresses = [];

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
        _addresses = Addresses;

    private async Task ReloadAsync() =>
        await OnReloadRequested.InvokeAsync();
    private string _addressRole = "billing";
    private Guid? _addressEntityId;
    private string _addressLine1 = "";
    private string _addressLine2 = "";
    private string _addressCity = "";
    private string _addressPostal = "";
    private string _addressCountry = "";
    private bool _addressBilling;
    private bool _addressShipping;

    private bool _showInactiveAddresses;
    private Guid? _editingAddressId;
    private string _editAddressRole = "billing";
    private Guid? _editAddressEntityId;
    private string _editAddressLine1 = "";
    private string _editAddressLine2 = "";
    private string _editAddressCity = "";
    private string _editAddressPostal = "";
    private string _editAddressCountry = "";
    private bool _editAddressBilling;
    private bool _editAddressShipping;
    private bool _editAddressActive = true;
    private IEnumerable<PartnerAddress> VisibleAddresses =>
        _addresses.Where(x => _showInactiveAddresses || x.IsActive);
    private async Task AddAddressAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected || _addressEntityId is null)
        {
            await SetActionProblemAsync(Missing("legalEntityId", UiText.T("Choose a legal entity for the address.")));
            return;
        }

        if (string.IsNullOrWhiteSpace(_addressLine1)
            || string.IsNullOrWhiteSpace(_addressCity)
            || _addressCountry.Trim().Length != 2)
        {
            await SetActionProblemAsync(Missing("addresses", UiText.T("An address needs line 1, city, and a two-letter country code.")));
            return;
        }

        var isDefaultBilling = _addressRole == "billing" && _addressBilling;
        var isDefaultShipping = _addressRole == "shipping" && _addressShipping;

        _busy = true;

        var result = await Api.PostAsync<PartnerAddress>(
            $"business-partners/{selected.Id}/addresses",
            new
            {
                role = _addressRole,
                legalEntityId = _addressEntityId,
                line1 = _addressLine1.Trim(),
                line2 = NullIfEmpty(_addressLine2),
                city = _addressCity.Trim(),
                postalCode = NullIfEmpty(_addressPostal),
                countryCode = _addressCountry.Trim().ToUpperInvariant(),
                isDefault = isDefaultBilling || isDefaultShipping,
                isDefaultBilling,
                isDefaultShipping,
            },
            idempotencyKey: NewKey("partner_address"));

        _busy = false;

        if (!result.Ok)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Address stored."));
        _addressLine1 = "";
        _addressLine2 = "";
        _addressCity = "";
        _addressPostal = "";
        _addressCountry = "";
        _addressBilling = false;
        _addressShipping = false;
        await ReloadAsync();
    }
    private void OnAddressRoleChanged()
    {
        if (_addressRole != "billing")
        {
            _addressBilling = false;
        }

        if (_addressRole != "shipping")
        {
            _addressShipping = false;
        }
    }
    private void ResetAddressEdit()
    {
        _editingAddressId = null;
        _editAddressRole = "billing";
        _editAddressEntityId = null;
        _editAddressLine1 = "";
        _editAddressLine2 = "";
        _editAddressCity = "";
        _editAddressPostal = "";
        _editAddressCountry = "";
        _editAddressBilling = false;
        _editAddressShipping = false;
        _editAddressActive = true;
    }
    private async Task StartEditAddressAsync(PartnerAddress address)
    {
        await ClearParentAlertsAsync();
        _editingAddressId = address.Id;
        _editAddressRole = address.Role;
        _editAddressEntityId = address.LegalEntityId;
        _editAddressLine1 = address.Line1;
        _editAddressLine2 = address.Line2 ?? "";
        _editAddressCity = address.City;
        _editAddressPostal = address.PostalCode ?? "";
        _editAddressCountry = address.CountryCode;
        _editAddressBilling = address.IsDefaultBilling;
        _editAddressShipping = address.IsDefaultShipping;
        _editAddressActive = address.IsActive;
    }
    private async Task CancelEditAddressAsync()
    {
        ResetAddressEdit();
        await SetActionProblemAsync(null);
    }
    private void OnEditAddressRoleChanged()
    {
        if (_editAddressRole != "billing")
        {
            _editAddressBilling = false;
        }

        if (_editAddressRole != "shipping")
        {
            _editAddressShipping = false;
        }
    }
    private async Task SaveAddressAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected || _editingAddressId is not { } addressId)
        {
            return;
        }

        var existing = _addresses.FirstOrDefault(x => x.Id == addressId);

        if (existing is null)
        {
            ResetAddressEdit();
            return;
        }

        if (_editAddressEntityId is not { } legalEntityId)
        {
            await SetActionProblemAsync(Missing("legalEntityId", UiText.T("Choose a legal entity for the address.")));
            return;
        }

        if (string.IsNullOrWhiteSpace(_editAddressLine1)
            || string.IsNullOrWhiteSpace(_editAddressCity)
            || _editAddressCountry.Trim().Length != 2)
        {
            await SetActionProblemAsync(Missing("addresses", UiText.T("An address needs line 1, city, and a two-letter country code.")));
            return;
        }

        var isDefaultBilling = _editAddressRole == "billing" && _editAddressBilling;
        var isDefaultShipping = _editAddressRole == "shipping" && _editAddressShipping;

        _busy = true;

        var result = await Api.PatchAsync<PartnerAddress>(
            $"business-partners/{selected.Id}/addresses/{addressId}",
            new
            {
                role = _editAddressRole,
                legalEntityId,
                line1 = _editAddressLine1.Trim(),
                line2 = NullIfEmpty(_editAddressLine2),
                city = _editAddressCity.Trim(),
                postalCode = NullIfEmpty(_editAddressPostal),
                countryCode = _editAddressCountry.Trim().ToUpperInvariant(),
                isDefault = isDefaultBilling || isDefaultShipping,
                isDefaultBilling,
                isDefaultShipping,
                isActive = _editAddressActive,
            },
            existing.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Address updated."));
        ResetAddressEdit();
        await ReloadAsync();
    }
    private async Task DeactivateAddressAsync(PartnerAddress address)
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PartnerAddress>(
            $"business-partners/{selected.Id}/addresses/{address.Id}/deactivate",
            new { },
            ifMatch: address.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Address deactivated."));

        if (_editingAddressId == address.Id)
        {
            ResetAddressEdit();
        }

        await ReloadAsync();
    }
    private string EntityCode(Guid entityId) =>
        Entities.FirstOrDefault(x => x.Id == entityId)?.Code ?? entityId.ToString()[..8];
    private static string AddressDefaults(PartnerAddress address) =>
        address.IsDefaultBilling && address.IsDefaultShipping ? UiText.T("Billing · Shipping")
        : address.IsDefaultBilling ? UiText.T("Billing")
        : address.IsDefaultShipping ? UiText.T("Shipping")
        : address.IsDefault ? UiText.T("Default")
        : "—";
    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";
    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
