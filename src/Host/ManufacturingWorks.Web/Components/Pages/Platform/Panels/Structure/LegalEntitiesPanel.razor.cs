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

public partial class LegalEntitiesPanel
{
    [Parameter] public bool Active { get; set; }

    [Parameter] public EventCallback<StructureNotice> OnNotice { get; set; }

    [Parameter] public EventCallback<string> OnReload { get; set; }

    [Parameter] public IReadOnlyList<Organization> Organizations { get; set; } = [];

    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public Guid? PreselectOrganizationId { get; set; }

    private bool _busy;
    private string _entityFilter = "";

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

    private LegalEntity? _editingEntity;
    private ApiProblem? _editEntityProblem;

    private string _editEntityName = "";
    private string _editEntityTimeZone = "";
    private string _editEntityCurrency = "";
    private string _editEntityTaxRegistrationNumber = "";
    private bool _editEntityVatRegistered;
    private string _editEntityTaxOfficeCode = "";
    private string _editEntityRegisteredAddress = "";

    private Guid? _appliedPreselectOrganizationId;

    private IReadOnlyList<LegalEntity> FilteredEntities
    {
        get
        {
            var token = _entityFilter.Trim();

            if (token.Length == 0)
            {
                return Entities;
            }

            return Entities
                .Where(entity => Contains(token, entity.Code, entity.Name, entity.CountryCode, entity.TimeZone, entity.BaseCurrency, entity.TaxRegistrationNumber, entity.TaxOfficeCode, entity.RegisteredAddress, entity.IsVatRegistered ? "vat registered pkp" : "not vat registered", Display.Label(entity.Status)))
                .ToList();
        }
    }

    protected override void OnParametersSet()
    {
        if (PreselectOrganizationId is { } organizationId && organizationId != _appliedPreselectOrganizationId)
        {
            _appliedPreselectOrganizationId = organizationId;
            _newEntityOrganizationId = organizationId;
        }
    }

    private async Task CreateEntityAsync()
    {
        _busy = true;
        _entityFormProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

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

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Legal entity {0} created.", result.Value.Code)));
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
        await OnReload.InvokeAsync("all");
    }

    private async Task StartEditEntity(LegalEntity entity)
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
        _editingEntity = null;
        _editEntityProblem = null;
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
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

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
        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Legal entity {0} updated.", result.Value.Code)));
        await OnReload.InvokeAsync("entities");
    }

    private async Task DeactivateEntityAsync(LegalEntity entity)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PostAsync<LegalEntity>($"legal-entities/{entity.Id}/deactivate", ifMatch: entity.Version);
        _busy = false;

        if (!result.Ok)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Legal entity {0} deactivated.", entity.Code)));
        await OnReload.InvokeAsync("all");
    }

    private async Task ReactivateEntityAsync(LegalEntity entity)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PatchAsync<LegalEntity>(
            $"legal-entities/{entity.Id}",
            new { status = "active" },
            entity.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Legal entity {0} reactivated.", entity.Code)));
        await OnReload.InvokeAsync("all");
    }

    private static string DeactivateEntityPrompt(LegalEntity entity) =>
        UiText.T("Deactivate legal entity {0} · {1}? It must have no active facilities or warehouses, and it can be reactivated later.", entity.Code, entity.Name);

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
