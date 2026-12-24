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

public partial class IdentityTabPanel
{
    [Parameter] public BusinessPartner? Selected { get; set; }

    [Parameter] public int SelectionToken { get; set; }

    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public bool CanManage { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<BusinessPartner> PartnerUpdated { get; set; }

    private bool _busy;
    private (Guid Id, int Version, int Token) _seedSignature;
    private string _editName = "";
    private string _editCountry = "";
    private bool _editIsCustomer;
    private bool _editIsSupplier;
    private bool _editIsActive;
    private Guid? _editLegalEntityId;

    private async Task SetActionProblemAsync(ApiProblem? problem) =>
        await ActionProblemChanged.InvokeAsync(problem);

    private async Task SetSuccessAsync(string? success) =>
        await SuccessChanged.InvokeAsync(success);

    private async Task ClearParentAlertsAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
    }

    private async Task CloseModalAsync() =>
        await OnClose.InvokeAsync();

    protected override void OnParametersSet()
    {
        if (Selected is not { } selected)
        {
            return;
        }

        var signature = (selected.Id, selected.Version, SelectionToken);

        if (signature == _seedSignature)
        {
            return;
        }

        _seedSignature = signature;
        _editName = selected.Name;
        _editCountry = selected.CountryCode;
        _editIsCustomer = selected.IsCustomer;
        _editIsSupplier = selected.IsSupplier;
        _editIsActive = selected.IsActive;
        _editLegalEntityId = selected.LegalEntityId;
    }
    private async Task UpdatePartnerAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<BusinessPartner>(
            $"business-partners/{selected.Id}",
            new
            {
                name = _editName.Trim(),
                countryCode = _editCountry.Trim().ToUpperInvariant(),
                isCustomer = _editIsCustomer,
                isSupplier = _editIsSupplier,
                isActive = _editIsActive,
                legalEntityId = ApiNull.Guid(_editLegalEntityId),
            },
            selected.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await PartnerUpdated.InvokeAsync(result.Value);
        await SetSuccessAsync(UiText.T("Partner {0} updated.", result.Value.Code));
    }
}
