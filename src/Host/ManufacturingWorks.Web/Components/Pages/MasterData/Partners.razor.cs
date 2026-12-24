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

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class Partners
{
    private bool _loading = true;
    private bool _createMode;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private string? _pendingSuccess;
    private string _workspaceTab = "partners";
    private List<LegalEntity> _entities = [];
    private List<BusinessPartner> _partners = [];
    private List<PaymentTerms> _terms = [];
    private ApiProblem? _termsProblem;
    private BusinessPartner? _selectedPartner;
    private int _selectionToken;
    private bool _detailResetTab = true;

    private bool _canManage => Session.HasPermission("masterdata.partner.manage");

    private bool _canManageTerms => Session.HasPermission("masterdata.payment-term.manage");

    private bool _canReadTerms => Session.HasPermission("masterdata.payment-term.read") || _canManageTerms;

    private void SetActionProblem(ApiProblem? problem) =>
        _actionProblem = problem;

    private void SetSuccess(string? success) =>
        _success = success;

    private async Task ReloadTermsAsync() =>
        await LoadTermsAsync();

    private async Task SelectPartnerFromDirectoryAsync(BusinessPartner partner) =>
        await SelectPartnerAsync(partner, resetTab: true);

    private Task SelectPartnerAsync(BusinessPartner partner, bool resetTab = true)
    {
        _actionProblem = null;
        _success = null;
        _pendingSuccess = null;
        _selectedPartner = partner;
        _detailResetTab = resetTab;
        _selectionToken++;
        return Task.CompletedTask;
    }

    private void CloseModal()
    {
        _selectedPartner = null;
        _actionProblem = null;
        _pendingSuccess = null;
    }

    private async Task HandlePartnersReloadRequestedAsync()
    {
        await LoadPartnersAsync();

        if (_selectedPartner is not null)
        {
            _selectedPartner = _partners.FirstOrDefault(x => x.Id == _selectedPartner.Id) ?? _selectedPartner;
        }
    }

    private async Task HandlePartnerCreatedAsync((BusinessPartner Partner, string Success) created)
    {
        await LoadPartnersAsync();
        _workspaceTab = "partners";
        _actionProblem = null;
        _success = null;
        _pendingSuccess = created.Success;
        _selectedPartner = created.Partner;
        _detailResetTab = true;
        _selectionToken++;
    }

    private void HandleDetailLoaded()
    {
        if (_pendingSuccess is not null)
        {
            _success = _pendingSuccess;
            _pendingSuccess = null;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        _createMode = IsCreatePath();
        Nav.LocationChanged += HandleLocationChanged;

        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadReferenceAsync();
        await LoadPartnersAsync();
        _loading = false;
    }

    private bool IsCreatePath() =>
        string.Equals(new Uri(Nav.Uri).AbsolutePath.TrimEnd('/'), "/partners/new", StringComparison.OrdinalIgnoreCase);

    private void HandleLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        _createMode = IsCreatePath();

        if (_createMode)
        {
            CloseModal();
        }

        _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        Nav.LocationChanged -= HandleLocationChanged;
    }

    private async Task LoadReferenceAsync()
    {
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value;

        await LoadTermsAsync();
    }

    private async Task LoadTermsAsync()
    {
        if (!_canReadTerms)
        {
            return;
        }

        var terms = await Api.GetAllAsync<PaymentTerms>("payment-terms");

        if (terms.Ok && terms.Value is not null)
        {
            _terms = terms.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
            _termsProblem = null;
        }
        else
        {
            _termsProblem = terms.Problem;
        }
    }

    private async Task LoadPartnersAsync()
    {
        _pageProblem = null;
        var result = await Api.GetAllAsync<BusinessPartner>("business-partners");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _partners = result.Value;
    }
}
