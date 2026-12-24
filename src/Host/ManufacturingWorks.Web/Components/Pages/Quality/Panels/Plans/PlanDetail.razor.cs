using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Plans;

public partial class PlanDetail
{
    [Parameter] public InspectionPlan Plan { get; set; } = null!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public string Timezone { get; set; } = "";

    [Parameter] public EventCallback OnClose { get; set; }

    private string CurrentRevisionLabel
    {
        get
        {
            var current = Plan.Revisions.FirstOrDefault(x => x.Id == Plan.CurrentRevisionId);
            return current is null
                ? "—"
                : Plan.CurrentRevisionPinned
                    ? UiText.T("Revision {0} · pinned", current.RevisionNumber)
                    : UiText.T("Revision {0}", current.RevisionNumber);
        }
    }
}
