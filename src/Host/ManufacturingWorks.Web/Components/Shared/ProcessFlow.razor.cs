using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ProcessFlow
{
    [Parameter, EditorRequired] public string AppKey { get; set; } = "";

    private WorkspaceApp? App =>
        AppCatalog.All.FirstOrDefault(app => string.Equals(app.Key, AppKey, StringComparison.OrdinalIgnoreCase));

    protected override void OnInitialized()
    {
        Nav.LocationChanged += HandleLocationChanged;
    }

    private void HandleLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        Nav.LocationChanged -= HandleLocationChanged;
    }

    private string Href(string href)
    {
        if (EntityQuery is not { } entity)
        {
            return href;
        }

        var separator = href.Contains('?') ? "&" : "?";
        return $"{href}{separator}entity={Uri.EscapeDataString(entity)}";
    }

    private string? EntityQuery
    {
        get
        {
            var query = new Uri(Nav.Uri).Query;

            if (string.IsNullOrEmpty(query))
            {
                return null;
            }

            foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2);

                if (pair.Length == 2 && string.Equals(Uri.UnescapeDataString(pair[0]), "entity", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(pair[1]);
                }
            }

            return null;
        }
    }

    private bool IsActive(string href)
    {
        var current = new Uri(Nav.Uri).AbsolutePath.TrimEnd('/');
        var target = AppCatalog.PathOf(href).TrimEnd('/');

        return string.Equals(current, target, StringComparison.OrdinalIgnoreCase);
    }
}
