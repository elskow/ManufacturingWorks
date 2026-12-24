using Blazicons;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class QuickCreateMenu
{
    private sealed record CreateAction(string LabelKey, string Href, SvgIcon Icon, string Permission)
    {
        public string Label => UiText.T(LabelKey);
    }

    private static readonly CreateAction[] AllActions =
    [
        new("Sales order", "/sales/orders#create-sales-order", Lucide.Tag, "sales.order.manage"),
        new("Purchase requisition", "/procurement/requisitions#create-requisition", Lucide.Clipboard, "procurement.requisition.manage"),
        new("Production order", "/manufacturing/orders#create-production-order", Lucide.Factory, "manufacturing.order.manage"),
        new("Item", "/items/new", Lucide.Package, "masterdata.item.manage"),
        new("Business partner", "/partners/new", Lucide.Users, "masterdata.partner.manage"),
        new("Journal entry", "/accounting/journals#create-manual-journal", Lucide.Book, "accounting.journal.manage")
    ];

    private IReadOnlyList<CreateAction> Actions =>
        AllActions.Where(action => Session.HasPermission(action.Permission)).ToArray();
}
