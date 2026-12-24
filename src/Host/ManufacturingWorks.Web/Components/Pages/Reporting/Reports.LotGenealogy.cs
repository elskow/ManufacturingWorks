using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Reporting;

public partial class Reports
{
    private void BuildGenealogyVisuals(LotGenealogyResult genealogy)
    {
        ResetVisuals();
        _metrics =
        [
            new(UiText.T("Parent lots"), genealogy.Parents.Count.ToString(CultureInfo.InvariantCulture), genealogy.Parents.Count == 1 ? UiText.T("1 lot") : UiText.T("{0} lots", genealogy.Parents.Count)),
            new(UiText.T("Child lots"), genealogy.Children.Count.ToString(CultureInfo.InvariantCulture), genealogy.Children.Count == 1 ? UiText.T("1 lot") : UiText.T("{0} lots", genealogy.Children.Count)),
            new(UiText.T("Max depth"), genealogy.MaxDepthReached.ToString(CultureInfo.InvariantCulture), UiText.T("Depth limit {0}", genealogy.MaxDepthLimit)),
            new(UiText.T("Cycle"), genealogy.CycleDetected ? UiText.T("Detected") : UiText.T("None"), genealogy.CycleDetected ? UiText.T("Loop in lot flow") : UiText.T("Acyclic trace"), genealogy.CycleDetected ? "error" : "success"),
            new(UiText.T("Trace"), genealogy.Truncated ? UiText.T("Truncated") : UiText.T("Complete"), genealogy.Truncated ? UiText.T("Depth or cycle limit reached") : UiText.T("Every branch resolved"), genealogy.Truncated ? "warn" : "success"),
        ];
    }

    private IReadOnlyList<string> GenealogyCsvRow(string relation, LotGenealogyLink link) =>
    [
        relation,
        link.Depth.ToString(CultureInfo.InvariantCulture),
        link.LotCode,
        $"{link.ItemCode} · {link.ItemName}",
        FormatQuantity(link.Quantity.Amount, link.Quantity.Uom),
        Display.Label(link.SourceType),
        ShortId(link.ProductionOrderId),
        Display.TimestampInZone(link.CreatedAt, CurrentTimezone),
    ];

}
