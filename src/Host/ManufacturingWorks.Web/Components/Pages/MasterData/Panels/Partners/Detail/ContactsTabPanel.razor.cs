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

public partial class ContactsTabPanel
{
    [Parameter] public BusinessPartner? Selected { get; set; }

    [Parameter] public IReadOnlyList<PartnerContact> Contacts { get; set; } = [];

    [Parameter] public bool CanManage { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback OnReloadRequested { get; set; }

    private bool _busy;
    private IReadOnlyList<PartnerContact> _contacts = [];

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
        _contacts = Contacts;

    private async Task ReloadAsync() =>
        await OnReloadRequested.InvokeAsync();
    private string _contactName = "";
    private string _contactEmail = "";
    private string _contactPhone = "";
    private string _contactRole = "";

    private bool _showInactiveContacts;
    private Guid? _editingContactId;
    private string _editContactName = "";
    private string _editContactEmail = "";
    private string _editContactPhone = "";
    private string _editContactRole = "";
    private bool _editContactActive = true;
    private IEnumerable<PartnerContact> VisibleContacts =>
        _contacts.Where(x => _showInactiveContacts || x.IsActive);
    private async Task AddContactAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_contactName))
        {
            await SetActionProblemAsync(Missing("name", UiText.T("Enter a contact name.")));
            return;
        }

        if (string.IsNullOrWhiteSpace(_contactEmail) && string.IsNullOrWhiteSpace(_contactPhone))
        {
            await SetActionProblemAsync(Missing("contacts", UiText.T("A contact needs an email or a phone.")));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PartnerContact>(
            $"business-partners/{selected.Id}/contacts",
            new
            {
                name = _contactName.Trim(),
                email = NullIfEmpty(_contactEmail),
                phone = NullIfEmpty(_contactPhone),
                role = NullIfEmpty(_contactRole),
            },
            idempotencyKey: NewKey("partner_contact"));

        _busy = false;

        if (!result.Ok)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Contact stored."));
        _contactName = "";
        _contactEmail = "";
        _contactPhone = "";
        _contactRole = "";
        await ReloadAsync();
    }
    private void ResetContactEdit()
    {
        _editingContactId = null;
        _editContactName = "";
        _editContactEmail = "";
        _editContactPhone = "";
        _editContactRole = "";
        _editContactActive = true;
    }
    private async Task StartEditContactAsync(PartnerContact contact)
    {
        await ClearParentAlertsAsync();
        _editingContactId = contact.Id;
        _editContactName = contact.Name;
        _editContactEmail = contact.Email ?? "";
        _editContactPhone = contact.Phone ?? "";
        _editContactRole = contact.Role ?? "";
        _editContactActive = contact.IsActive;
    }
    private async Task CancelEditContactAsync()
    {
        ResetContactEdit();
        await SetActionProblemAsync(null);
    }
    private async Task SaveContactAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected || _editingContactId is not { } contactId)
        {
            return;
        }

        var existing = _contacts.FirstOrDefault(x => x.Id == contactId);

        if (existing is null)
        {
            ResetContactEdit();
            return;
        }

        if (string.IsNullOrWhiteSpace(_editContactName))
        {
            await SetActionProblemAsync(Missing("name", UiText.T("Enter a contact name.")));
            return;
        }

        if (string.IsNullOrWhiteSpace(_editContactEmail) && string.IsNullOrWhiteSpace(_editContactPhone))
        {
            await SetActionProblemAsync(Missing("contacts", UiText.T("A contact needs an email or a phone.")));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<PartnerContact>(
            $"business-partners/{selected.Id}/contacts/{contactId}",
            new
            {
                name = _editContactName.Trim(),
                email = NullIfEmpty(_editContactEmail),
                phone = NullIfEmpty(_editContactPhone),
                role = NullIfEmpty(_editContactRole),
                isActive = _editContactActive,
            },
            existing.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Contact updated."));
        ResetContactEdit();
        await ReloadAsync();
    }
    private async Task DeactivateContactAsync(PartnerContact contact)
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PartnerContact>(
            $"business-partners/{selected.Id}/contacts/{contact.Id}/deactivate",
            new { },
            ifMatch: contact.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Contact deactivated."));

        if (_editingContactId == contact.Id)
        {
            ResetContactEdit();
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
