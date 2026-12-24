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

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public sealed record StructureNotice(ApiProblem? Problem, string? Message);

public partial class Structure
{
    [Parameter] public string? Section { get; set; }

    private static readonly string[] KnownSections =
    [
        "entities", "facilities", "warehouses", "locations", "departments",
    ];

    private string? CurrentSection => Section is null
        ? null
        : KnownSections.FirstOrDefault(x => string.Equals(x, Section, StringComparison.OrdinalIgnoreCase));

    private bool IsSection(string name) => CurrentSection == name;

    private string Subtitle => CurrentSection switch
    {
        "entities" => UiText.T("Companies that scope accounting, tax identity, and base currency."),
        "facilities" => UiText.T("Plants and operational sites belonging to a legal entity."),
        "warehouses" => UiText.T("Stocking points, their facilities, and default location policies."),
        "locations" => UiText.T("Bins, staging, and receiving areas across every warehouse."),
        "departments" => UiText.T("Departments and cost centers that scope requisitions, production, and reporting."),
        _ => UiText.T("Set up the legal entities, facilities, warehouses, storage locations, and departments that scope every operational document."),
    };

    private bool _loading = true;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;


    private List<Organization> _organizations = [];
    private List<LegalEntity> _entities = [];
    private List<Facility> _facilities = [];
    private List<Warehouse> _warehouses = [];
    private Dictionary<Guid, List<StorageLocation>> _locationsByWarehouse = [];
    private int _locationTotal;
    private List<Department> _departments = [];
    private Guid? _selectedWarehouseId;
    private Guid? _preselectOrganizationId;


    private sealed record FootprintRow(string Label, IReadOnlyList<DistributionBar.Segment> Segments)
    {
        public decimal Total => Segments.Sum(segment => segment.Count);
    }

    private sealed record AreaSummary(string Label, string Href, int Count, int Active, int Inactive, string Description);

    private sealed record NextStepInfo(string Text, string LinkLabel, string Href);


    private bool HasActiveEntity => _entities.Any(x => x.Status == "active");

    private bool HasActiveFacility => _facilities.Any(x => x.Status == "active");

    private bool HasActiveWarehouse => _warehouses.Any(x => x.Status == "active");

    private IReadOnlyList<AreaSummary> Areas
    {
        get
        {
            var activeLocations = _locationsByWarehouse.Values.Sum(locations => locations.Count(location => location.Status == "active"));

            return
            [
                new(UiText.T("Legal entities"), "/structure/entities", _entities.Count, _entities.Count(x => x.Status == "active"), _entities.Count(x => x.Status != "active"), UiText.T("Companies, tax identity, and base currency")),
                new(UiText.T("Facilities"), "/structure/facilities", _facilities.Count, _facilities.Count(x => x.Status == "active"), _facilities.Count(x => x.Status != "active"), UiText.T("Plants and operational sites")),
                new(UiText.T("Warehouses"), "/structure/warehouses", _warehouses.Count, _warehouses.Count(x => x.Status == "active"), _warehouses.Count(x => x.Status != "active"), UiText.T("Stocking points and their policies")),
                new(UiText.T("Storage locations"), "/structure/locations", _locationTotal, activeLocations, _locationTotal - activeLocations, UiText.T("Bins, staging, and receiving areas")),
                new(UiText.T("Departments"), "/structure/departments", _departments.Count, _departments.Count(x => x.Status == "active"), _departments.Count(x => x.Status != "active"), UiText.T("Departments, cost centers, and ownership")),
            ];
        }
    }

    private NextStepInfo NextStep
    {
        get
        {
            if (_entities.Count == 0)
            {
                return new(UiText.T("Start with a legal entity; facilities and warehouses build on it."), UiText.T("Open legal entities"), "/structure/entities");
            }

            if (!HasActiveEntity)
            {
                return new(UiText.T("All legal entities are inactive. Reactivate one before adding facilities or warehouses."), UiText.T("Open legal entities"), "/structure/entities");
            }

            if (_facilities.Count == 0)
            {
                return new(UiText.T("Add a facility under an active legal entity to site your operations."), UiText.T("Open facilities"), "/structure/facilities");
            }

            if (!HasActiveFacility)
            {
                return new(UiText.T("All facilities are inactive. Reactivate one before adding warehouses."), UiText.T("Open facilities"), "/structure/facilities");
            }

            if (_warehouses.Count == 0)
            {
                return new(UiText.T("Create a warehouse under an active facility; it starts with a default storage location."), UiText.T("Open warehouses"), "/structure/warehouses");
            }

            if (!HasActiveWarehouse)
            {
                return new(UiText.T("All warehouses are inactive. Reactivate one to restore its default storage location."), UiText.T("Open warehouses"), "/structure/warehouses");
            }

            if (_departments.Count == 0)
            {
                return new(UiText.T("Add a department and cost center so requisitions and production orders can route to an owner."), UiText.T("Open departments"), "/structure/departments");
            }

            return new(UiText.T("Every area has at least one active record. Review storage locations or add departments for routing."), UiText.T("Open departments"), "/structure/departments");
        }
    }

    private IReadOnlyList<AppLink> GovernanceLinks
    {
        get
        {
            var links = new List<AppLink>();

            if (Session.HasPermission("platform.user.manage"))
            {
                links.Add(new AppLink(UiText.T("Access"), "/access"));
            }

            if (Session.HasPermission("platform.audit.read"))
            {
                links.Add(new AppLink(UiText.T("Audit"), "/audit"));
            }

            if (Session.HasPermission("platform.integration.manage"))
            {
                links.Add(new AppLink(UiText.T("Integrations"), "/integrations"));
            }

            if (Session.HasPermission("platform.settings.manage") && Session.TenantId is not null)
            {
                links.Add(new AppLink(UiText.T("Tenant settings"), "/platform/settings"));
            }

            links.Add(new AppLink(UiText.T("Security"), "/platform/security"));

            return links;
        }
    }

    private IReadOnlyList<FootprintRow> EntityFootprint
    {
        get
        {
            var rows = new List<FootprintRow>();

            foreach (var entity in _entities)
            {
                var segments = new[]
                {
                    new DistributionBar.Segment(UiText.T("Facilities"), _facilities.Count(facility => facility.LegalEntityId == entity.Id), "accent"),
                    new DistributionBar.Segment(UiText.T("Warehouses"), _warehouses.Count(warehouse => warehouse.LegalEntityId == entity.Id), "ok")
                };
                var row = new FootprintRow($"{entity.Code} · {entity.Name}", segments);

                if (row.Total > 0)
                {
                    rows.Add(row);
                }
            }

            return rows;
        }
    }


    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadAllAsync();
        _loading = false;
    }

    private async Task LoadAllAsync()
    {
        _pageProblem = null;

        if (!await LoadOrganizationsAsync()
            || !await LoadEntitiesAsync()
            || !await LoadFacilitiesAsync()
            || !await LoadWarehousesAsync()
            || !await LoadDepartmentsAsync())
        {
            return;
        }

        await LoadLocationsAsync();
    }

    private async Task<bool> LoadOrganizationsAsync()
    {
        var result = await Api.GetAllAsync<Organization>("organizations");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return false;
        }

        _organizations = result.Value.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();
        return true;
    }

    private async Task<bool> LoadEntitiesAsync()
    {
        var result = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return false;
        }

        _entities = result.Value.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();
        return true;
    }

    private async Task<bool> LoadFacilitiesAsync()
    {
        var result = await Api.GetAllAsync<Facility>("facilities");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return false;
        }

        _facilities = result.Value.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();
        return true;
    }

    private async Task<bool> LoadWarehousesAsync()
    {
        var result = await Api.GetAllAsync<Warehouse>("warehouses");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return false;
        }

        _warehouses = result.Value.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();

        if (_selectedWarehouseId is null || _warehouses.All(x => x.Id != _selectedWarehouseId))
        {
            _selectedWarehouseId = _warehouses.FirstOrDefault()?.Id;
        }

        return true;
    }

    private async Task<bool> LoadDepartmentsAsync()
    {
        var result = await Api.GetAllAsync<Department>("departments");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return false;
        }

        _departments = result.Value.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();
        return true;
    }

    private async Task<bool> LoadLocationsAsync()
    {
        _pageProblem = null;

        var locationsByWarehouse = new Dictionary<Guid, List<StorageLocation>>();
        var total = 0;

        foreach (var warehouse in _warehouses)
        {
            var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouse.Id}/storage-locations");

            if (!result.Ok || result.Value is null)
            {
                _pageProblem = result.Problem;
                return false;
            }

            var locations = result.Value
                .OrderByDescending(x => x.IsDefault)
                .ThenBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();

            locationsByWarehouse[warehouse.Id] = locations;
            total += locations.Count;
        }

        _locationsByWarehouse = locationsByWarehouse;
        _locationTotal = total;
        return true;
    }



    private void NoticeReceived(StructureNotice notice)
    {
        _actionProblem = notice.Problem;
        _success = notice.Message;
    }

    private async Task ReloadAsync(string kind)
    {
        switch (kind)
        {
            case "organizations":
                await LoadOrganizationsAsync();
                break;
            case "entities":
                await LoadEntitiesAsync();
                break;
            case "facilities":
                await LoadFacilitiesAsync();
                break;
            case "warehouses":
                await LoadWarehousesAsync();
                break;
            case "departments":
                await LoadDepartmentsAsync();
                break;
            case "locations":
                await LoadLocationsAsync();
                break;
            default:
                await LoadAllAsync();
                break;
        }
    }

    private void OrganizationCreated(Guid organizationId)
    {
        _preselectOrganizationId = organizationId;
    }

    private void WarehouseCreated(Guid warehouseId)
    {
        _selectedWarehouseId = warehouseId;
    }
}
