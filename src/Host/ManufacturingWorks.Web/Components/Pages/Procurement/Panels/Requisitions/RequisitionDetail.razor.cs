using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Requisitions;

public partial class RequisitionDetail
{
    [Parameter, EditorRequired] public PurchaseRequisition Requisition { get; set; } = default!;

    [Parameter, EditorRequired] public IReadOnlyList<PurchaseOrder> Orders { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Department> Departments { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<DocumentFlow.Step> Flow { get; set; } = [];

    [Parameter] public string RequestedBy { get; set; } = "";

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<PurchaseRequisition> OnResubmit { get; set; }

    [Parameter] public EventCallback<PurchaseRequisition> OnRevise { get; set; }

    [Parameter] public EventCallback<PurchaseRequisition> OnCancel { get; set; }

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _canOrderManage => Session.HasPermission("procurement.order.manage");

    private bool _canRequisitionManage => Session.HasPermission("procurement.requisition.manage");

    private bool CanResubmit(PurchaseRequisition requisition) =>
        _canRequisitionManage && requisition.Status == "draft";

    private bool CanRevise(PurchaseRequisition requisition) =>
        _canRequisitionManage && requisition.Status is "draft" or "rejected";

    private bool CanCancel(PurchaseRequisition requisition) =>
        _canRequisitionManage && requisition.Status is "draft" or "rejected";

    private PurchaseOrder? LinkedPurchaseOrderFor(PurchaseRequisition requisition) =>
        Orders.FirstOrDefault(x => x.Source.DocumentId == requisition.Id && x.Status != "cancelled");

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string DepartmentLabel(Guid? departmentId)
    {
        var department = departmentId is { } id ? Departments.FirstOrDefault(x => x.Id == id) : null;
        return department is null ? ShortId(departmentId) : $"{department.Code} · {department.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
