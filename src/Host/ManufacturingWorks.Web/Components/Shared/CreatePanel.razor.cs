using Blazicons;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class CreatePanel
{
    [Parameter, EditorRequired] public string Label { get; set; } = "";

    [Parameter] public string? Description { get; set; }

    [Parameter] public SvgIcon Icon { get; set; } = Lucide.Plus;

    [Parameter] public string? Id { get; set; }

    [Parameter] public bool Compact { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    private readonly string _generatedId = $"create-panel-{Guid.NewGuid():N}";
    private bool _open;

    private string HostId => Id ?? _generatedId;

    private void Open() => _open = true;

    public void Close() => _open = false;

    private void Dismiss() => Close();
}
