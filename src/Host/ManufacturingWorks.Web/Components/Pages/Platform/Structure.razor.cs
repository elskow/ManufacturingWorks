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
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private string _entityFilter = "";
    private string _facilityFilter = "";
    private string _warehouseFilter = "";
    private string _locationFilter = "";
    private string _departmentFilter = "";
    private Guid? _departmentEntityFilter;
    private Guid? _departmentFacilityFilter;

    private List<Organization> _organizations = [];
    private List<LegalEntity> _entities = [];
    private List<Facility> _facilities = [];
    private List<Warehouse> _warehouses = [];
    private Dictionary<Guid, List<StorageLocation>> _locationsByWarehouse = [];
    private int _locationTotal;
    private List<Department> _departments = [];

    private string _newOrganizationCode = "";
    private string _newOrganizationName = "";
    private ApiProblem? _organizationFormProblem;

    private Guid? _newEntityOrganizationId;
    private string _newEntityCode = "";
    private string _newEntityName = "";
    private string _newEntityCountry = "";
    private string _newEntityTimeZone = "";
    private string _newEntityCurrency = "";
    private string _newEntityTaxRegistrationNumber = "";
    private bool _newEntityVatRegistered;
    private string _newEntityTaxOfficeCode = "";
    private string _newEntityRegisteredAddress = "";
    private ApiProblem? _entityFormProblem;

    private Guid? _newFacilityEntityId;
    private string _newFacilityCode = "";
    private string _newFacilityName = "";
    private string _newFacilityLine1 = "";
    private string _newFacilityLine2 = "";
    private string _newFacilityCity = "";
    private string _newFacilityPostalCode = "";
    private string _newFacilityCountry = "";
    private ApiProblem? _facilityFormProblem;

    private Guid? _newWarehouseFacilityId;
    private string _newWarehouseCode = "";
    private string _newWarehouseName = "";
    private ApiProblem? _warehouseFormProblem;

    private Guid? _selectedWarehouseId;
    private Guid? _newLocationWarehouseId;
    private string _newLocationCode = "";
    private string _newLocationName = "";
    private ApiProblem? _locationFormProblem;

    private Guid? _newDepartmentEntityId;
    private Guid? _newDepartmentFacilityId;
    private string _newDepartmentCode = "";
    private string _newDepartmentName = "";
    private string _newDepartmentCostCenter = "";
    private ApiProblem? _departmentFormProblem;

    private LegalEntity? _editingEntity;
    private Facility? _editingFacility;
    private Warehouse? _editingWarehouse;
    private Department? _editingDepartment;
    private StorageLocation? _editingLocation;
    private ApiProblem? _editEntityProblem;
    private ApiProblem? _editFacilityProblem;
    private ApiProblem? _editWarehouseProblem;
    private ApiProblem? _editDepartmentProblem;
    private ApiProblem? _editLocationProblem;

    private string _editEntityName = "";
    private string _editEntityTimeZone = "";
    private string _editEntityCurrency = "";
    private string _editEntityTaxRegistrationNumber = "";
    private bool _editEntityVatRegistered;
    private string _editEntityTaxOfficeCode = "";
    private string _editEntityRegisteredAddress = "";

    private string _editFacilityName = "";
    private string _editFacilityLine1 = "";
    private string _editFacilityLine2 = "";
    private string _editFacilityCity = "";
    private string _editFacilityPostalCode = "";
    private string _editFacilityCountry = "";

    private string _editWarehouseName = "";
    private Guid? _editWarehouseFacilityId;

    private string _editDepartmentName = "";
    private string _editDepartmentCostCenter = "";
    private Guid? _editDepartmentFacilityId;

    private string _editLocationName = "";
    private string _editLocationZone = "";
    private int _editLocationPutawayPriority;
    private int _editLocationPickPriority;

    private sealed record FootprintRow(string Label, IReadOnlyList<DistributionBar.Segment> Segments)
    {
        public decimal Total => Segments.Sum(segment => segment.Count);
    }

    private sealed record AreaSummary(string Label, string Href, int Count, int Active, int Inactive, string Description);

    private sealed record NextStepInfo(string Text, string LinkLabel, string Href);

    private bool EditOpen => _editingEntity is not null
        || _editingFacility is not null
        || _editingWarehouse is not null
        || _editingDepartment is not null
        || _editingLocation is not null;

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

    private IReadOnlyList<LegalEntity> FilteredEntities
    {
        get
        {
            var token = _entityFilter.Trim();

            if (token.Length == 0)
            {
                return _entities;
            }

            return _entities
                .Where(entity => Contains(token, entity.Code, entity.Name, entity.CountryCode, entity.TimeZone, entity.BaseCurrency, entity.TaxRegistrationNumber, entity.TaxOfficeCode, entity.RegisteredAddress, entity.IsVatRegistered ? "vat registered pkp" : "not vat registered", Display.Label(entity.Status)))
                .ToList();
        }
    }

    private IReadOnlyList<Facility> FilteredFacilities
    {
        get
        {
            var token = _facilityFilter.Trim();

            if (token.Length == 0)
            {
                return _facilities;
            }

            return _facilities
                .Where(facility => Contains(token, facility.Code, facility.Name, EntityLabel(facility.LegalEntityId), AddressText(facility.Address), Display.Label(facility.Status)))
                .ToList();
        }
    }

    private IReadOnlyList<Warehouse> FilteredWarehouses
    {
        get
        {
            var token = _warehouseFilter.Trim();

            if (token.Length == 0)
            {
                return _warehouses;
            }

            return _warehouses
                .Where(warehouse => Contains(token, warehouse.Code, warehouse.Name, EntityLabel(warehouse.LegalEntityId), FacilityLabel(warehouse.FacilityId), Display.Label(warehouse.Status)))
                .ToList();
        }
    }

    private IReadOnlyList<StorageLocation> SelectedLocations =>
        _selectedWarehouseId is { } warehouseId && _locationsByWarehouse.TryGetValue(warehouseId, out var locations)
            ? locations
            : [];

    private IReadOnlyList<Department> FilteredDepartments
    {
        get
        {
            var token = _departmentFilter.Trim();

            return _departments
                .Where(department => _departmentEntityFilter is null || department.LegalEntityId == _departmentEntityFilter)
                .Where(department => _departmentFacilityFilter is null || department.FacilityId == _departmentFacilityFilter)
                .Where(department => token.Length == 0 || Contains(token, department.Code, department.Name, department.CostCenterCode, EntityLabel(department.LegalEntityId), DepartmentFacilityLabel(department.FacilityId), Display.Label(department.Status)))
                .ToList();
        }
    }

    private IReadOnlyList<Facility> DepartmentFilterFacilities =>
        _departmentEntityFilter is { } entityId
            ? _facilities.Where(facility => facility.LegalEntityId == entityId).ToList()
            : _facilities;

    private IReadOnlyList<Facility> NewDepartmentFacilities =>
        _newDepartmentEntityId is { } entityId
            ? _facilities.Where(facility => facility.Status == "active" && facility.LegalEntityId == entityId).ToList()
            : [];

    private IReadOnlyList<StorageLocation> FilteredLocations
    {
        get
        {
            var locations = SelectedLocations;
            var token = _locationFilter.Trim();

            if (token.Length == 0)
            {
                return locations;
            }

            return locations
                .Where(location => Contains(token, location.Code, location.Name, WarehouseLabel(location.WarehouseId), Display.Label(location.Status), location.IsDefault ? "default" : ""))
                .ToList();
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

        var activeIds = _warehouses.Where(x => x.Status == "active").Select(x => x.Id).ToHashSet();

        if (_newLocationWarehouseId is null || !activeIds.Contains(_newLocationWarehouseId.Value))
        {
            _newLocationWarehouseId = _selectedWarehouseId is { } selected && activeIds.Contains(selected)
                ? selected
                : _warehouses.FirstOrDefault(x => x.Status == "active")?.Id;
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

    private void WarehouseSelectionChanged()
    {
        _locationFilter = "";
    }

    private async Task CreateOrganizationAsync()
    {
        _busy = true;
        _organizationFormProblem = null;
        _actionProblem = null;
        _success = null;

        var result = await Api.PostAsync<Organization>("organizations", new
        {
            code = _newOrganizationCode.Trim(),
            name = _newOrganizationName.Trim(),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _organizationFormProblem = result.Problem;
            return;
        }

        _success = UiText.T("Organization {0} created.", result.Value.Code);
        _newOrganizationCode = "";
        _newOrganizationName = "";
        _newEntityOrganizationId = result.Value.Id;
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-organization");
        await LoadOrganizationsAsync();
    }

    private async Task CreateEntityAsync()
    {
        _busy = true;
        _entityFormProblem = null;
        _actionProblem = null;
        _success = null;

        if (_newEntityOrganizationId is not { } organizationId)
        {
            _entityFormProblem = Missing("organizationId", UiText.T("Choose an organization."));
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<LegalEntity>("legal-entities", new
        {
            organizationId,
            code = _newEntityCode.Trim(),
            name = _newEntityName.Trim(),
            countryCode = _newEntityCountry.Trim(),
            timeZone = _newEntityTimeZone.Trim(),
            baseCurrency = _newEntityCurrency.Trim(),
            taxRegistrationNumber = NullIfEmpty(_newEntityTaxRegistrationNumber),
            isVatRegistered = _newEntityVatRegistered,
            taxOfficeCode = NullIfEmpty(_newEntityTaxOfficeCode),
            registeredAddress = NullIfEmpty(_newEntityRegisteredAddress),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _entityFormProblem = result.Problem;
            return;
        }

        _success = UiText.T("Legal entity {0} created.", result.Value.Code);
        _newEntityCode = "";
        _newEntityName = "";
        _newEntityCountry = "";
        _newEntityTimeZone = "";
        _newEntityCurrency = "";
        _newEntityTaxRegistrationNumber = "";
        _newEntityVatRegistered = false;
        _newEntityTaxOfficeCode = "";
        _newEntityRegisteredAddress = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-legal-entity");
        await LoadAllAsync();
    }

    private async Task CreateFacilityAsync()
    {
        _busy = true;
        _facilityFormProblem = null;
        _actionProblem = null;
        _success = null;

        if (_newFacilityEntityId is not { } entityId)
        {
            _facilityFormProblem = Missing("legalEntityId", UiText.T("Choose a legal entity."));
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<Facility>("facilities", new
        {
            legalEntityId = entityId,
            code = _newFacilityCode.Trim(),
            name = _newFacilityName.Trim(),
            address = new
            {
                line1 = _newFacilityLine1.Trim(),
                line2 = NullIfEmpty(_newFacilityLine2),
                city = _newFacilityCity.Trim(),
                postalCode = NullIfEmpty(_newFacilityPostalCode),
                countryCode = _newFacilityCountry.Trim(),
            },
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _facilityFormProblem = result.Problem;
            return;
        }

        _success = UiText.T("Facility {0} created.", result.Value.Code);
        _newFacilityCode = "";
        _newFacilityName = "";
        _newFacilityLine1 = "";
        _newFacilityLine2 = "";
        _newFacilityCity = "";
        _newFacilityPostalCode = "";
        _newFacilityCountry = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-facility");
        await LoadAllAsync();
    }

    private async Task CreateWarehouseAsync()
    {
        _busy = true;
        _warehouseFormProblem = null;
        _actionProblem = null;
        _success = null;

        if (_newWarehouseFacilityId is not { } facilityId)
        {
            _warehouseFormProblem = Missing("facilityId", UiText.T("Choose an active facility."));
            _busy = false;
            return;
        }

        var facility = _facilities.FirstOrDefault(x => x.Id == facilityId);

        if (facility is null)
        {
            _warehouseFormProblem = Missing("facilityId", UiText.T("The facility is no longer in this list."));
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<Warehouse>("warehouses", new
        {
            facilityId,
            legalEntityId = facility.LegalEntityId,
            code = _newWarehouseCode.Trim(),
            name = _newWarehouseName.Trim(),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _warehouseFormProblem = result.Problem;
            return;
        }

        _success = UiText.T("Warehouse {0} created with its default storage location.", result.Value.Code);
        _newWarehouseCode = "";
        _newWarehouseName = "";
        _selectedWarehouseId = result.Value.Id;
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-warehouse");
        await LoadAllAsync();
    }

    private async Task CreateLocationAsync()
    {
        _busy = true;
        _locationFormProblem = null;
        _actionProblem = null;
        _success = null;

        if (_newLocationWarehouseId is not { } warehouseId)
        {
            _locationFormProblem = Missing("warehouseId", UiText.T("Choose an active warehouse."));
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations", new
        {
            code = _newLocationCode.Trim(),
            name = NullIfEmpty(_newLocationName),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _locationFormProblem = result.Problem;
            return;
        }

        _success = UiText.T("Storage location {0} created.", result.Value.Code);
        _newLocationCode = "";
        _newLocationName = "";
        _selectedWarehouseId = result.Value.WarehouseId;
        _locationFilter = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-storage-location");
        await LoadLocationsAsync();
    }

    private void StartEditEntity(LegalEntity entity)
    {
        ClearEdit();
        _editingEntity = entity;
        _editEntityName = entity.Name;
        _editEntityTimeZone = entity.TimeZone;
        _editEntityCurrency = entity.BaseCurrency;
        _editEntityTaxRegistrationNumber = entity.TaxRegistrationNumber ?? "";
        _editEntityVatRegistered = entity.IsVatRegistered;
        _editEntityTaxOfficeCode = entity.TaxOfficeCode ?? "";
        _editEntityRegisteredAddress = entity.RegisteredAddress ?? "";
        _actionProblem = null;
        _success = null;
    }

    private void StartEditFacility(Facility facility)
    {
        ClearEdit();
        _editingFacility = facility;
        _editFacilityName = facility.Name;
        _editFacilityLine1 = facility.Address?.Line1 ?? "";
        _editFacilityLine2 = facility.Address?.Line2 ?? "";
        _editFacilityCity = facility.Address?.City ?? "";
        _editFacilityPostalCode = facility.Address?.PostalCode ?? "";
        _editFacilityCountry = facility.Address?.CountryCode ?? "";
        _actionProblem = null;
        _success = null;
    }

    private void StartEditWarehouse(Warehouse warehouse)
    {
        ClearEdit();
        _editingWarehouse = warehouse;
        _editWarehouseName = warehouse.Name;
        _editWarehouseFacilityId = warehouse.FacilityId;
        _actionProblem = null;
        _success = null;
    }

    private void StartEditDepartment(Department department)
    {
        ClearEdit();
        _editingDepartment = department;
        _editDepartmentName = department.Name;
        _editDepartmentCostCenter = department.CostCenterCode ?? "";
        _editDepartmentFacilityId = department.FacilityId;
        _actionProblem = null;
        _success = null;
    }

    private void StartEditLocation(StorageLocation location)
    {
        ClearEdit();
        _editingLocation = location;
        _editLocationName = location.Name;
        _editLocationZone = location.Zone ?? "";
        _editLocationPutawayPriority = location.PutawayPriority;
        _editLocationPickPriority = location.PickPriority;
        _actionProblem = null;
        _success = null;
    }

    private void CloseEdit()
    {
        if (_busy)
        {
            return;
        }

        ClearEdit();
    }

    private void ClearEdit()
    {
        _editingEntity = null;
        _editingFacility = null;
        _editingWarehouse = null;
        _editingDepartment = null;
        _editingLocation = null;
        _editEntityProblem = null;
        _editFacilityProblem = null;
        _editWarehouseProblem = null;
        _editDepartmentProblem = null;
        _editLocationProblem = null;
    }

    private static string TaxIdentity(LegalEntity entity)
    {
        var taxRegistration = string.IsNullOrWhiteSpace(entity.TaxRegistrationNumber) ? UiText.T("None") : entity.TaxRegistrationNumber;

        return entity.IsVatRegistered ? UiText.T("{0} · VAT registered", taxRegistration) : taxRegistration;
    }

    private async Task SaveEntityAsync()
    {
        if (_editingEntity is not { } entity)
        {
            return;
        }

        _busy = true;
        _editEntityProblem = null;
        _actionProblem = null;
        _success = null;

        var result = await Api.PatchAsync<LegalEntity>(
            $"legal-entities/{entity.Id}",
            new
            {
                name = _editEntityName.Trim(),
                timeZone = _editEntityTimeZone.Trim(),
                baseCurrency = _editEntityCurrency.Trim(),
                taxRegistrationNumber = _editEntityTaxRegistrationNumber.Trim(),
                isVatRegistered = _editEntityVatRegistered,
                taxOfficeCode = _editEntityTaxOfficeCode.Trim(),
                registeredAddress = _editEntityRegisteredAddress.Trim(),
            },
            entity.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _editEntityProblem = result.Problem;
            return;
        }

        ClearEdit();
        _success = UiText.T("Legal entity {0} updated.", result.Value.Code);
        await LoadEntitiesAsync();
    }

    private async Task SaveFacilityAsync()
    {
        if (_editingFacility is not { } facility)
        {
            return;
        }

        _busy = true;
        _editFacilityProblem = null;
        _actionProblem = null;
        _success = null;

        var result = await Api.PatchAsync<Facility>(
            $"facilities/{facility.Id}",
            new
            {
                name = _editFacilityName.Trim(),
                address = new
                {
                    line1 = _editFacilityLine1.Trim(),
                    line2 = NullIfEmpty(_editFacilityLine2),
                    city = _editFacilityCity.Trim(),
                    postalCode = NullIfEmpty(_editFacilityPostalCode),
                    countryCode = _editFacilityCountry.Trim(),
                },
            },
            facility.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _editFacilityProblem = result.Problem;
            return;
        }

        ClearEdit();
        _success = UiText.T("Facility {0} updated.", result.Value.Code);
        await LoadFacilitiesAsync();
    }

    private async Task SaveWarehouseAsync()
    {
        if (_editingWarehouse is not { } warehouse)
        {
            return;
        }

        _busy = true;
        _editWarehouseProblem = null;
        _actionProblem = null;
        _success = null;

        var result = await Api.PatchAsync<Warehouse>(
            $"warehouses/{warehouse.Id}",
            new Dictionary<string, object?>
            {
                ["name"] = _editWarehouseName.Trim(),
                ["facilityId"] = _editWarehouseFacilityId,
            },
            warehouse.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _editWarehouseProblem = result.Problem;
            return;
        }

        ClearEdit();
        _success = UiText.T("Warehouse {0} updated.", result.Value.Code);
        await LoadWarehousesAsync();
    }

    private async Task SaveDepartmentAsync()
    {
        if (_editingDepartment is not { } department)
        {
            return;
        }

        _busy = true;
        _editDepartmentProblem = null;
        _actionProblem = null;
        _success = null;

        var result = await Api.PatchAsync<Department>(
            $"departments/{department.Id}",
            new Dictionary<string, object?>
            {
                ["name"] = _editDepartmentName.Trim(),
                ["costCenterCode"] = NullIfEmpty(_editDepartmentCostCenter),
                ["facilityId"] = _editDepartmentFacilityId,
            },
            department.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _editDepartmentProblem = result.Problem;
            return;
        }

        ClearEdit();
        _success = UiText.T("Department {0} updated.", result.Value.Code);
        await LoadDepartmentsAsync();
    }

    private async Task SaveLocationAsync()
    {
        if (_editingLocation is not { } location)
        {
            return;
        }

        _busy = true;
        _editLocationProblem = null;
        _actionProblem = null;
        _success = null;

        var result = await Api.PatchAsync<StorageLocation>(
            $"storage-locations/{location.Id}",
            new
            {
                name = _editLocationName.Trim(),
                zone = _editLocationZone.Trim(),
                putawayPriority = _editLocationPutawayPriority,
                pickPriority = _editLocationPickPriority,
            },
            location.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _editLocationProblem = result.Problem;
            return;
        }

        ClearEdit();
        _success = UiText.T("Storage location {0} updated.", result.Value.Code);
        await LoadLocationsAsync();
    }

    private async Task DeactivateEntityAsync(LegalEntity entity)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PostAsync<LegalEntity>($"legal-entities/{entity.Id}/deactivate", ifMatch: entity.Version);
        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Legal entity {0} deactivated.", entity.Code);
        await LoadAllAsync();
    }

    private async Task DeactivateFacilityAsync(Facility facility)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PostAsync<Facility>($"facilities/{facility.Id}/deactivate", ifMatch: facility.Version);
        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Facility {0} deactivated.", facility.Code);
        await LoadAllAsync();
    }

    private async Task DeactivateWarehouseAsync(Warehouse warehouse)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PostAsync<Warehouse>($"warehouses/{warehouse.Id}/deactivate", ifMatch: warehouse.Version);
        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Warehouse {0} deactivated.", warehouse.Code);
        await LoadAllAsync();
    }

    private async Task CreateDepartmentAsync()
    {
        _busy = true;
        _departmentFormProblem = null;
        _actionProblem = null;
        _success = null;

        if (_newDepartmentEntityId is not { } entityId)
        {
            _departmentFormProblem = Missing("legalEntityId", UiText.T("Choose a legal entity."));
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<Department>("departments", new
        {
            legalEntityId = entityId,
            facilityId = _newDepartmentFacilityId,
            code = _newDepartmentCode.Trim(),
            name = _newDepartmentName.Trim(),
            costCenterCode = NullIfEmpty(_newDepartmentCostCenter),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _departmentFormProblem = result.Problem;
            return;
        }

        _success = UiText.T("Department {0} created.", result.Value.Code);
        _newDepartmentCode = "";
        _newDepartmentName = "";
        _newDepartmentCostCenter = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-department");
        await LoadDepartmentsAsync();
    }

    private async Task DeactivateLocationAsync(StorageLocation location)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PostAsync<StorageLocation>($"storage-locations/{location.Id}/deactivate", ifMatch: location.Version);
        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Storage location {0} deactivated.", location.Code);
        await LoadLocationsAsync();
    }

    private async Task DeactivateDepartmentAsync(Department department)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PostAsync<Department>($"departments/{department.Id}/deactivate", ifMatch: department.Version);
        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Department {0} deactivated.", department.Code);
        await LoadDepartmentsAsync();
    }

    private async Task ReactivateEntityAsync(LegalEntity entity)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PatchAsync<LegalEntity>(
            $"legal-entities/{entity.Id}",
            new { status = "active" },
            entity.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Legal entity {0} reactivated.", entity.Code);
        await LoadAllAsync();
    }

    private async Task ReactivateFacilityAsync(Facility facility)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PatchAsync<Facility>(
            $"facilities/{facility.Id}",
            new { status = "active" },
            facility.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Facility {0} reactivated.", facility.Code);
        await LoadAllAsync();
    }

    private async Task ReactivateDepartmentAsync(Department department)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PatchAsync<Department>(
            $"departments/{department.Id}",
            new { status = "active" },
            department.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Department {0} reactivated.", department.Code);
        await LoadAllAsync();
    }

    private async Task ReactivateLocationAsync(StorageLocation location)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PatchAsync<StorageLocation>(
            $"storage-locations/{location.Id}",
            new { status = "active" },
            location.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Storage location {0} reactivated.", location.Code);
        await LoadAllAsync();
    }

    private async Task ReactivateWarehouseAsync(Warehouse warehouse)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PatchAsync<Warehouse>(
            $"warehouses/{warehouse.Id}",
            new { status = "active" },
            warehouse.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Warehouse {0} reactivated with its default storage location.", warehouse.Code);
        await LoadAllAsync();
    }

    private string EntityLabel(Guid id) =>
        _entities.FirstOrDefault(x => x.Id == id) is { } entity ? $"{entity.Code} · {entity.Name}" : UiText.T("Unassigned");

    private string FacilityLabel(Guid? id) =>
        id is { } facilityId && _facilities.FirstOrDefault(x => x.Id == facilityId) is { } facility
            ? $"{facility.Code} · {facility.Name}"
            : UiText.T("Unassigned");

    private string WarehouseLabel(Guid id) =>
        _warehouses.FirstOrDefault(x => x.Id == id) is { } warehouse ? $"{warehouse.Code} · {warehouse.Name}" : UiText.T("Unassigned");

    private string DepartmentFacilityLabel(Guid? id) =>
        id is { } facilityId ? FacilityLabel(facilityId) : UiText.T("Legal entity-wide");

    private void DepartmentEntityFilterChanged()
    {
        if (_departmentFacilityFilter is { } facilityId
            && _facilities.FirstOrDefault(x => x.Id == facilityId)?.LegalEntityId != _departmentEntityFilter)
        {
            _departmentFacilityFilter = null;
        }
    }

    private void NewDepartmentEntityChanged()
    {
        if (_newDepartmentFacilityId is { } facilityId
            && _facilities.FirstOrDefault(x => x.Id == facilityId)?.LegalEntityId != _newDepartmentEntityId)
        {
            _newDepartmentFacilityId = null;
        }
    }

    private int LocationCount(Guid warehouseId) =>
        _locationsByWarehouse.TryGetValue(warehouseId, out var locations) ? locations.Count : 0;

    private string LocationCountLabel(Guid warehouseId)
    {
        var count = LocationCount(warehouseId);
        return UiText.T(count == 1 ? "{0} location" : "{0} locations", count);
    }

    private static string DeactivateEntityPrompt(LegalEntity entity) =>
        UiText.T("Deactivate legal entity {0} · {1}? It must have no active facilities or warehouses, and it can be reactivated later.", entity.Code, entity.Name);

    private static string DeactivateFacilityPrompt(Facility facility) =>
        UiText.T("Deactivate facility {0} · {1}? It must have no active warehouses, and it can be reactivated later.", facility.Code, facility.Name);

    private static string DeactivateWarehousePrompt(Warehouse warehouse) =>
        UiText.T("Deactivate warehouse {0} · {1}? It must have no active storage locations other than its default; the default location deactivates with the warehouse and is restored on reactivation.", warehouse.Code, warehouse.Name);

    private string DeactivateLocationPrompt(StorageLocation location) =>
        UiText.T("Deactivate storage location {0} · {1} in warehouse {2}? It will no longer be available for stock movements; the default location of an active warehouse cannot be deactivated.", location.Code, location.Name, WarehouseLabel(location.WarehouseId));

    private static string DeactivateDepartmentPrompt(Department department) =>
        UiText.T("Deactivate department {0} · {1}? It stays in history and inactive departments cannot be selected on new documents.", department.Code, department.Name);

    private static string AddressText(Address? address)
    {
        if (address is null)
        {
            return UiText.T("Not recorded");
        }

        var parts = new[] { address.Line1, address.Line2, address.City, address.PostalCode, address.CountryCode }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .ToArray();

        return parts.Length == 0 ? UiText.T("Not recorded") : string.Join(", ", parts);
    }

    private static bool Contains(string token, params string?[] values) =>
        values.Any(value => value is not null && value.Contains(token, StringComparison.OrdinalIgnoreCase));

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? FieldMessage(ApiProblem? problem, string field)
    {
        if (problem is null || !problem.Fields.TryGetValue(field, out var value))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(value) && value.Any(char.IsWhiteSpace))
        {
            return value;
        }

        return string.IsNullOrWhiteSpace(problem.Detail) ? UiText.T("Check this field.") : problem.Detail;
    }

    private static string? Invalid(ApiProblem? problem, string field) =>
        problem?.Fields.ContainsKey(field) == true ? "true" : null;

    private static string? DescribedBy(string? hintId, string errorId, ApiProblem? problem, string field) =>
        Invalid(problem, field) is null
            ? hintId
            : hintId is null
                ? errorId
                : $"{hintId} {errorId}";

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
