using System.Globalization;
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

namespace ManufacturingWorks.Web.Components.Pages.MasterData.Panels.Partners;

public partial class NewPartnerPanel
{
    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public EventCallback<(BusinessPartner Partner, string Success)> OnPartnerCreated { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    private bool _busy;

    private async Task SetActionProblemAsync(ApiProblem? problem) =>
        await ActionProblemChanged.InvokeAsync(problem);

    private async Task SetSuccessAsync(string? success) =>
        await SuccessChanged.InvokeAsync(success);

    private async Task ClearParentAlertsAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
    }

    private string _newCode = "";
    private string _newName = "";
    private string _newCountry = "";
    private bool _newIsCustomer = true;
    private bool _newIsSupplier = true;
    private Guid? _newLegalEntityId;
    private string _newAddressRole = "billing";
    private Guid? _newAddressEntityId;
    private string _newAddressLine1 = "";
    private string _newAddressCity = "";
    private string _newAddressPostal = "";
    private string _newAddressCountry = "";
    private bool _newAddressBilling;
    private bool _newAddressShipping;
    private string _newContactName = "";
    private string _newContactEmail = "";
    private string _newContactPhone = "";

    private async Task CreatePartnerAsync()
    {
        await ClearParentAlertsAsync();

        if (_newAddressEntityId is not null || !string.IsNullOrWhiteSpace(_newAddressLine1))
        {
            if (_newAddressEntityId is null
                || string.IsNullOrWhiteSpace(_newAddressLine1)
                || string.IsNullOrWhiteSpace(_newAddressCity)
                || _newAddressCountry.Trim().Length != 2)
            {
                await SetActionProblemAsync(Missing("addresses", UiText.T("An address needs a legal entity, line 1, city, and a two-letter country code.")));
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(_newContactName)
            && string.IsNullOrWhiteSpace(_newContactEmail)
            && string.IsNullOrWhiteSpace(_newContactPhone))
        {
            await SetActionProblemAsync(Missing("contacts", UiText.T("A contact needs an email or a phone.")));
            return;
        }

        _busy = true;

        var addresses = new List<object>();

        if (_newAddressEntityId is { } addressEntity)
        {
            addresses.Add(new
            {
                role = _newAddressRole,
                legalEntityId = addressEntity,
                line1 = _newAddressLine1.Trim(),
                city = _newAddressCity.Trim(),
                postalCode = NullIfEmpty(_newAddressPostal),
                countryCode = _newAddressCountry.Trim().ToUpperInvariant(),
                isDefault = _newAddressBilling || _newAddressShipping,
                isDefaultBilling = _newAddressBilling,
                isDefaultShipping = _newAddressShipping,
            });
        }

        var contacts = new List<object>();

        if (!string.IsNullOrWhiteSpace(_newContactName))
        {
            contacts.Add(new
            {
                name = _newContactName.Trim(),
                email = NullIfEmpty(_newContactEmail),
                phone = NullIfEmpty(_newContactPhone),
            });
        }

        var body = new Dictionary<string, object?>
        {
            ["code"] = _newCode.Trim().ToUpperInvariant(),
            ["name"] = _newName.Trim(),
            ["countryCode"] = _newCountry.Trim().ToUpperInvariant(),
            ["isCustomer"] = _newIsCustomer,
            ["isSupplier"] = _newIsSupplier,
        };

        if (_newLegalEntityId is { } linkedEntity)
        {
            body["legalEntityId"] = linkedEntity;
        }

        if (addresses.Count > 0)
        {
            body["addresses"] = addresses;
        }

        if (contacts.Count > 0)
        {
            body["contacts"] = contacts;
        }

        var result = await Api.PostAsync<BusinessPartner>("business-partners", body, idempotencyKey: NewKey("partner_create"));
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        var created = result.Value;
        _newCode = "";
        _newName = "";
        _newCountry = "";
        _newAddressLine1 = "";
        _newAddressCity = "";
        _newAddressPostal = "";
        _newAddressCountry = "";
        _newAddressBilling = false;
        _newAddressShipping = false;
        _newContactName = "";
        _newContactEmail = "";
        _newContactPhone = "";
        await OnPartnerCreated.InvokeAsync((created, UiText.T("Partner {0} created.", created.Code)));
        Nav.NavigateTo("/partners");
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
