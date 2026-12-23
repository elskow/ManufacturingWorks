using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.CorrectiveActions;

public partial class CorrectiveActionDetail
{
    [Parameter, EditorRequired] public CorrectiveAction Action { get; set; } = default!;

    [Parameter] public IReadOnlyList<Membership> Members { get; set; } = [];

    [Parameter] public IReadOnlyList<Nonconformance> Nonconformances { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public string Timezone { get; set; } = "";

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<CorrectiveAction> OnCloseAction { get; set; }

    [Parameter] public EventCallback<CorrectiveAction> OnLinkNonconformance { get; set; }

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _canCapaManage => Session.HasPermission("quality.capa.manage");

    private bool IsOverdue =>
        Action.Status == "open"
        && string.CompareOrdinal(Action.DueDate.ToString("yyyy-MM-dd"), QualitySupport.Today(Timezone)) < 0;

    private string OwnerLabel =>
        Members.FirstOrDefault(x => x.UserId == Action.OwnerId)?.Email
        ?? (Action.OwnerId == Session.UserId ? Session.Email : null)
        ?? QualitySupport.ShortId(Action.OwnerId);
}
