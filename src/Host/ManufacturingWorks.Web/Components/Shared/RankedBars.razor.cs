using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class RankedBars
{
    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public string? Caption { get; set; }

    [Parameter] public string Unit { get; set; } = "";

    [Parameter] public Func<decimal, string>? ValueFormat { get; set; }

    [Parameter] public bool ToneBySign { get; set; }

    private decimal Max => Items.Count == 0 ? 0 : Items.Max(item => Math.Abs(item.Value));

    private string Display(Item item) =>
        ValueFormat is not null
            ? ValueFormat(item.Value)
            : $"{item.Value.ToString("0.##", CultureInfo.InvariantCulture)} {UnitFor(item.Value)}";

    private string UnitFor(decimal value) =>
        value == 1 ? Unit : UiText.T("{0}s", Unit);

    public sealed record Item(string Label, decimal Value);
}
