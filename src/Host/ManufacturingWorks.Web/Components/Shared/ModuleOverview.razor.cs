using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ModuleOverview
{
    [Parameter, EditorRequired] public string AppKey { get; set; } = "";

    private WorkspaceApp? App =>
        AppCatalog.All.FirstOrDefault(app => string.Equals(app.Key, AppKey, StringComparison.OrdinalIgnoreCase));
}
