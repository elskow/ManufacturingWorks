using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.CorrectiveActions;

public partial class CorrectiveActionDetail
{
    [Parameter, EditorRequired] public CorrectiveAction Action { get; set; } = null!;

    [Parameter] public IReadOnlyList<Membership> Members { get; set; } = [];

    [Parameter] public IReadOnlyList<Nonconformance> Nonconformances { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public string Timezone { get; set; } = "";

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<CorrectiveAction> OnCloseAction { get; set; }

    [Parameter] public EventCallback<CorrectiveAction> OnLinkNonconformance { get; set; }

    [Inject] private SessionStore Session { get; set; } = null!;

    private bool CanCapaManage => Session.HasPermission("quality.capa.manage");

    private bool IsOverdue =>
        Action.Status == "open"
        && string.CompareOrdinal(Action.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), QualitySupport.Today(Timezone)) < 0;

    private string OwnerLabel =>
        Members.FirstOrDefault(x => x.UserId == Action.OwnerId)?.Email
        ?? (Action.OwnerId == Session.UserId ? Session.Email : null)
        ?? QualitySupport.ShortId(Action.OwnerId);
}
