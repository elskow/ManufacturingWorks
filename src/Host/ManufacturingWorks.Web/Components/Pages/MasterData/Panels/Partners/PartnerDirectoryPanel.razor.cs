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

public partial class PartnerDirectoryPanel
{
    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public bool CanManage { get; set; }

    [Parameter] public Guid? SelectedPartnerId { get; set; }

    [Parameter] public EventCallback<BusinessPartner> OnPartnerSelected { get; set; }

    private string _roleFilter = "all";
    private string _search = "";
    private string _activeFilter = "all";

    private IReadOnlyList<DistributionBar.Segment> PartnersByProfile =>
    [
        new(UiText.T("Customer"), Partners.Count(partner => partner.IsCustomer && !partner.IsSupplier), "accent"),
        new(UiText.T("Supplier"), Partners.Count(partner => partner.IsSupplier && !partner.IsCustomer), "ok"),
        new(UiText.T("Customer and supplier"), Partners.Count(partner => partner.IsCustomer && partner.IsSupplier), "muted")
    ];

    private bool HasPartnerFilters =>
        _roleFilter != "all"
        || _activeFilter != "all"
        || !string.IsNullOrWhiteSpace(_search);

    private IEnumerable<BusinessPartner> FilteredPartners =>
        Partners
            .Where(x => _activeFilter switch
            {
                "active" => x.IsActive,
                "inactive" => !x.IsActive,
                _ => true,
            })
            .Where(x => _roleFilter switch
            {
                "customer" => x.IsCustomer,
                "supplier" => x.IsSupplier,
                "both" => x.IsCustomer && x.IsSupplier,
                "none" => !x.IsCustomer && !x.IsSupplier,
                _ => true,
            })
            .Where(x => string.IsNullOrWhiteSpace(_search)
                || x.Code.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
                || x.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private void ToggleRoleFilter(string role)
    {
        _roleFilter = string.Equals(_roleFilter, role, StringComparison.Ordinal) ? "all" : role;
    }

    private void ResetPartnerFilters()
    {
        _roleFilter = "all";
        _activeFilter = "all";
        _search = "";
    }

    private async Task HandleRowKeyDownAsync(KeyboardEventArgs e, BusinessPartner partner)
    {
        if (e.Key is "Enter" or " ")
        {
            await OnPartnerSelected.InvokeAsync(partner);
        }
    }
}
