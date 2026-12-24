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


namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Structure;

public partial class FacilitiesPanel
{
    [Parameter] public bool Active { get; set; }

    [Parameter] public EventCallback<StructureNotice> OnNotice { get; set; }

    [Parameter] public EventCallback<string> OnReload { get; set; }

    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public IReadOnlyList<Facility> Facilities { get; set; } = [];

    private bool _busy;
    private string _facilityFilter = "";

    private Guid? _newFacilityEntityId;
    private string _newFacilityCode = "";
    private string _newFacilityName = "";
    private string _newFacilityLine1 = "";
    private string _newFacilityLine2 = "";
    private string _newFacilityCity = "";
    private string _newFacilityPostalCode = "";
    private string _newFacilityCountry = "";
    private ApiProblem? _facilityFormProblem;

    private Facility? _editingFacility;
    private ApiProblem? _editFacilityProblem;

    private string _editFacilityName = "";
    private string _editFacilityLine1 = "";
    private string _editFacilityLine2 = "";
    private string _editFacilityCity = "";
    private string _editFacilityPostalCode = "";
    private string _editFacilityCountry = "";

    private bool HasActiveEntity => Entities.Any(x => x.Status == "active");

    private IReadOnlyList<Facility> FilteredFacilities
    {
        get
        {
            var token = _facilityFilter.Trim();

            if (token.Length == 0)
            {
                return Facilities;
            }

            return Facilities
                .Where(facility => Contains(token, facility.Code, facility.Name, EntityLabel(facility.LegalEntityId), AddressText(facility.Address), Display.Label(facility.Status)))
                .ToList();
        }
    }

    private async Task CreateFacilityAsync()
    {
        _busy = true;
        _facilityFormProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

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

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Facility {0} created.", result.Value.Code)));
        _newFacilityCode = "";
        _newFacilityName = "";
        _newFacilityLine1 = "";
        _newFacilityLine2 = "";
        _newFacilityCity = "";
        _newFacilityPostalCode = "";
        _newFacilityCountry = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-facility");
        await OnReload.InvokeAsync("all");
    }

    private async Task StartEditFacility(Facility facility)
    {
        ClearEdit();
        _editingFacility = facility;
        _editFacilityName = facility.Name;
        _editFacilityLine1 = facility.Address?.Line1 ?? "";
        _editFacilityLine2 = facility.Address?.Line2 ?? "";
        _editFacilityCity = facility.Address?.City ?? "";
        _editFacilityPostalCode = facility.Address?.PostalCode ?? "";
        _editFacilityCountry = facility.Address?.CountryCode ?? "";
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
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
        _editingFacility = null;
        _editFacilityProblem = null;
    }

    private async Task SaveFacilityAsync()
    {
        if (_editingFacility is not { } facility)
        {
            return;
        }

        _busy = true;
        _editFacilityProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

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
        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Facility {0} updated.", result.Value.Code)));
        await OnReload.InvokeAsync("facilities");
    }

    private async Task DeactivateFacilityAsync(Facility facility)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PostAsync<Facility>($"facilities/{facility.Id}/deactivate", ifMatch: facility.Version);
        _busy = false;

        if (!result.Ok)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Facility {0} deactivated.", facility.Code)));
        await OnReload.InvokeAsync("all");
    }

    private async Task ReactivateFacilityAsync(Facility facility)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PatchAsync<Facility>(
            $"facilities/{facility.Id}",
            new { status = "active" },
            facility.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Facility {0} reactivated.", facility.Code)));
        await OnReload.InvokeAsync("all");
    }

    private static string DeactivateFacilityPrompt(Facility facility) =>
        UiText.T("Deactivate facility {0} · {1}? It must have no active warehouses, and it can be reactivated later.", facility.Code, facility.Name);

    private string EntityLabel(Guid id) =>
        Entities.FirstOrDefault(x => x.Id == id) is { } entity ? $"{entity.Code} · {entity.Name}" : UiText.T("Unassigned");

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
