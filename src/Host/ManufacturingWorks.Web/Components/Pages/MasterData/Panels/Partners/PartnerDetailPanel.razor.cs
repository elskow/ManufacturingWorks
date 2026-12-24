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

public partial class PartnerDetailPanel
{
    [Parameter] public BusinessPartner? Partner { get; set; }

    [Parameter] public int SelectionToken { get; set; }

    [Parameter] public bool ResetTab { get; set; }

    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public IReadOnlyList<PaymentTerms> Terms { get; set; } = [];

    [Parameter] public bool CanManage { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback OnPartnersReloadRequested { get; set; }

    [Parameter] public EventCallback OnDetailLoaded { get; set; }

    private bool _loadingDetail;
    private string _inspectorTab = "identity";
    private (Guid Id, int Token) _loadedSignature;
    private BusinessPartner? _selected;
    private List<PartnerAddress> _addresses = [];
    private List<PartnerContact> _contacts = [];
    private List<TaxRegistration> _taxes = [];
    private List<BusinessPartnerBankAccount> _bankAccounts = [];
    private CustomerProfile? _customerProfile;
    private SupplierProfile? _supplierProfile;
    private List<PriceList> _customerPriceLists = [];
    private Guid? _customerEntityId;
    private Guid? _supplierEntityId;
    private int _customerLoadToken;
    private int _supplierLoadToken;

    private async Task SetActionProblemAsync(ApiProblem? problem) =>
        await ActionProblemChanged.InvokeAsync(problem);

    private async Task ClearParentAlertsAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
    }

    protected override async Task OnParametersSetAsync()
    {
        if (Partner is null)
        {
            return;
        }

        if ((Partner.Id, SelectionToken) == _loadedSignature)
        {
            _selected = Partner;
            return;
        }

        _loadedSignature = (Partner.Id, SelectionToken);
        await ApplySelectionAsync(Partner, ResetTab);
        await OnDetailLoaded.InvokeAsync();
    }

    private async Task CloseModalAsync() =>
        await OnClose.InvokeAsync();
    private async Task LoadPartnerDetailAsync(Guid partnerId)
    {
        _addresses = [];
        _contacts = [];
        _taxes = [];
        _bankAccounts = [];
        _customerProfile = null;
        _supplierProfile = null;

        var addresses = await Api.GetAllAsync<PartnerAddress>($"business-partners/{partnerId}/addresses");
        var contacts = await Api.GetAllAsync<PartnerContact>($"business-partners/{partnerId}/contacts");
        var taxes = await Api.GetAllAsync<TaxRegistration>($"business-partners/{partnerId}/tax-registrations");
        var bankAccounts = await Api.GetAllAsync<BusinessPartnerBankAccount>($"business-partners/{partnerId}/bank-accounts");
        var defaultEntity = Entities.FirstOrDefault(x => x.Status == "active");

        if (!addresses.Ok || !contacts.Ok || !taxes.Ok || !bankAccounts.Ok)
        {
            await SetActionProblemAsync(addresses.Problem ?? contacts.Problem ?? taxes.Problem ?? bankAccounts.Problem);
        }
        else
        {
            _addresses = addresses.Value ?? [];
            _contacts = contacts.Value ?? [];
            _taxes = taxes.Value ?? [];
            _bankAccounts = bankAccounts.Value ?? [];
        }

        _customerEntityId = defaultEntity?.Id;
        _supplierEntityId = defaultEntity?.Id;
        await LoadCustomerProfileAsync();
        await LoadSupplierProfileAsync();
    }

    private async Task LoadCustomerProfileAsync()
    {
        _customerLoadToken++;
        _customerProfile = null;
        _customerPriceLists = [];

        if (_selected is not { } selected || _customerEntityId is not { } entityId)
        {
            return;
        }

        var priceLists = await Api.GetAllAsync<PriceList>($"price-lists?legalEntityId={entityId}");

        if (priceLists.Ok && priceLists.Value is not null)
        {
            _customerPriceLists = priceLists.Value.ToList();
        }

        var result = await Api.GetAsync<CustomerProfile>(
            $"business-partners/{selected.Id}/customer-profile?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            if (result.Status is not (404 or 0)
                && result.Problem is { } problem
                && problem.Code is not ("PLATFORM_RESOURCE_NOT_FOUND" or "MASTERDATA_SETTINGS_SCOPE_INVALID"))
            {
                await SetActionProblemAsync(problem);
            }

            return;
        }

        _customerProfile = result.Value;
        _customerEntityId = result.Value.LegalEntityId;
    }

    private async Task LoadSupplierProfileAsync()
    {
        _supplierLoadToken++;
        _supplierProfile = null;

        if (_selected is not { } selected || _supplierEntityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAsync<SupplierProfile>(
            $"business-partners/{selected.Id}/supplier-profile?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            if (result.Status is not (404 or 0)
                && result.Problem is { } problem
                && problem.Code is not ("PLATFORM_RESOURCE_NOT_FOUND" or "MASTERDATA_SETTINGS_SCOPE_INVALID"))
            {
                await SetActionProblemAsync(problem);
            }

            return;
        }

        _supplierProfile = result.Value;
        _supplierEntityId = result.Value.LegalEntityId;
    }


    private async Task HandleCustomerEntityChangedAsync(Guid? entityId)
    {
        _customerEntityId = entityId;
        await LoadCustomerProfileAsync();
    }

    private async Task HandleSupplierEntityChangedAsync(Guid? entityId)
    {
        _supplierEntityId = entityId;
        await LoadSupplierProfileAsync();
    }

    private async Task HandleCustomerProfileSavedAsync(CustomerProfile profile)
    {
        _customerProfile = profile;
        await OnPartnersReloadRequested.InvokeAsync();
    }

    private async Task HandleSupplierProfileSavedAsync(SupplierProfile profile)
    {
        _supplierProfile = profile;
        await OnPartnersReloadRequested.InvokeAsync();
    }

    private async Task HandlePartnerUpdatedAsync(BusinessPartner partner)
    {
        await OnPartnersReloadRequested.InvokeAsync();
        await ApplySelectionAsync(partner, resetTab: false);
    }

    private async Task ReloadDetailAsync()
    {
        if (_selected is { } selected)
        {
            await LoadPartnerDetailAsync(selected.Id);
        }
    }

    private async Task ApplySelectionAsync(BusinessPartner partner, bool resetTab = true)
    {
        await ClearParentAlertsAsync();
        _selected = partner;

        if (resetTab)
        {
            _inspectorTab = "identity";
        }

        _loadingDetail = true;
        StateHasChanged();

        await LoadPartnerDetailAsync(partner.Id);
        _loadingDetail = false;
    }
}
