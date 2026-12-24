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

public partial class OrganizationsPanel
{
    [Parameter] public EventCallback<StructureNotice> OnNotice { get; set; }

    [Parameter] public EventCallback<string> OnReload { get; set; }

    [Parameter] public EventCallback<Guid> OnOrganizationCreated { get; set; }

    private bool _busy;
    private string _newOrganizationCode = "";
    private string _newOrganizationName = "";
    private ApiProblem? _organizationFormProblem;

    private async Task CreateOrganizationAsync()
    {
        _busy = true;
        _organizationFormProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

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

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Organization {0} created.", result.Value.Code)));
        _newOrganizationCode = "";
        _newOrganizationName = "";
        await OnOrganizationCreated.InvokeAsync(result.Value.Id);
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-organization");
        await OnReload.InvokeAsync("organizations");
    }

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
}
