using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Receipts;

public partial class ReceiptDetail
{
    [Parameter, EditorRequired] public GoodsReceipt Receipt { get; set; } = default!;

    [Parameter, EditorRequired] public IReadOnlyList<PurchaseOrder> Orders { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<StorageLocation> Locations { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<DocumentFlow.Step> Flow { get; set; } = [];

    [Parameter] public EventCallback OnClose { get; set; }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string OrderNumber(Guid orderId) =>
        Orders.FirstOrDefault(x => x.Id == orderId)?.DocumentNumber ?? ShortId(orderId);

    private string WarehouseCode(Guid warehouseId) =>
        Warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? ShortId(warehouseId);

    private string LocationCode(Guid? locationId) =>
        locationId is { } id ? Locations.FirstOrDefault(x => x.Id == id)?.Code ?? ShortId(id) : UiText.T("Warehouse default");

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
