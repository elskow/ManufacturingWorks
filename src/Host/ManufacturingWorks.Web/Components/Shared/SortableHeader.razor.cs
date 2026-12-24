using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class SortableHeader
{
    [Parameter, EditorRequired] public string Label { get; set; } = "";

    [Parameter, EditorRequired] public string Field { get; set; } = "";

    [Parameter] public string? Sort { get; set; }

    [Parameter] public bool Descending { get; set; }

    [Parameter] public string? Class { get; set; }

    [Parameter] public EventCallback<string> OnSort { get; set; }

    private bool IsActive => string.Equals(Sort, Field, StringComparison.Ordinal);

    private string AriaSort => !IsActive
        ? "none"
        : Descending ? "descending" : "ascending";
}
