using Blazicons;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Receipts;

public partial class ReceiptsPanel
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter] public Guid? OrderPreselect { get; set; }

    [Parameter] public Guid? ReceiptPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private ApiProblem? _pageProblem;
    private string? _success;

    private List<Warehouse> _warehouses = [];
    private List<Item> _items = [];
    private List<PurchaseOrder> _orders = [];
    private List<PurchaseRequisition> _requisitions = [];
    private List<GoodsReceipt> _goodsReceipts = [];
    private List<StorageLocation> _receiptLocations = [];

    private GoodsReceipt? _selectedReceipt;
    private Guid? _appliedReceiptDetailPreselect;
    private Guid? _retryingReceiptId;
    private GoodsReceipt? _reversingReceipt;
    private string _reverseReason = "";
    private ApiProblem? _reverseProblem;
    private bool _reverseBusy;

    private bool CanReceiptPost => Session.HasPermission("procurement.receipt.post");
    private bool CanReturnManage => Session.HasPermission("procurement.return.manage");

    private List<Warehouse> WarehousesForEntity =>
        _warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal).ToList();

    private List<PurchaseOrder> ReceivableOrders =>
        _orders.Where(x => x.Status is "issued" or "partially_received").OrderBy(x => x.DocumentNumber, StringComparer.Ordinal).ToList();

    protected override async Task OnInitializedAsync()
    {
        var items = await Api.GetAllAsync<Item>("items");
        var warehouses = await Api.GetAllAsync<Warehouse>("warehouses");
        var requisitions = await Api.GetAllAsync<PurchaseRequisition>($"purchase-requisitions?legalEntityId={EntityId}");
        var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={EntityId}");
        var receipts = await Api.GetAllAsync<GoodsReceipt>($"goods-receipts?legalEntityId={EntityId}");

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _pageProblem = warehouses.Problem;
            return;
        }

        if (!requisitions.Ok || requisitions.Value is null)
        {
            _pageProblem = requisitions.Problem;
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!receipts.Ok || receipts.Value is null)
        {
            _pageProblem = receipts.Problem;
            return;
        }

        _items = items.Value;
        _warehouses = warehouses.Value;
        _requisitions = requisitions.Value;
        _orders = orders.Value;
        _goodsReceipts = receipts.Value;

        await LoadLocationsAsync();
    }

    protected override Task OnParametersSetAsync()
    {
        ApplyReceiptDetailPreselect();
        return Task.CompletedTask;
    }

    private async Task LoadAsync()
    {
        var entityId = EntityId;
        _pageProblem = null;
        _selectedReceipt = null;
        _orders = [];
        _requisitions = [];
        _goodsReceipts = [];

        var requisitions = await Api.GetAllAsync<PurchaseRequisition>($"purchase-requisitions?legalEntityId={entityId}");
        var orders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");
        var receipts = await Api.GetAllAsync<GoodsReceipt>($"goods-receipts?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!requisitions.Ok || requisitions.Value is null)
        {
            _pageProblem = requisitions.Problem;
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!receipts.Ok || receipts.Value is null)
        {
            _pageProblem = receipts.Problem;
            return;
        }

        _requisitions = requisitions.Value;
        _orders = orders.Value;
        _goodsReceipts = receipts.Value;
    }

    private async Task LoadLocationsAsync()
    {
        _receiptLocations = [];

        foreach (var warehouse in WarehousesForEntity)
        {
            var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouse.Id}/storage-locations");

            if (!result.Ok || result.Value is null)
            {
                _pageProblem = result.Problem;
                return;
            }

            _receiptLocations.AddRange(result.Value.Where(location => location.Status == "active"));
        }
    }

    private void ApplyReceiptDetailPreselect()
    {
        if (ReceiptPreselect is not { } receiptId || _appliedReceiptDetailPreselect == receiptId)
        {
            return;
        }

        var receipt = _goodsReceipts.FirstOrDefault(x => x.Id == receiptId);

        if (receipt is null)
        {
            return;
        }

        _appliedReceiptDetailPreselect = receiptId;
        _selectedReceipt = receipt;
    }

    private async Task ReceiptPostedAsync(GoodsReceipt receipt)
    {
        _success = receipt.Status == "posted"
            ? UiText.T("Goods receipt {0} posted.", receipt.Number)
            : UiText.T("Goods receipt {0} saved as open and awaits inventory posting.", receipt.Number);
        await LoadAsync();
        _selectedReceipt = _goodsReceipts.FirstOrDefault(x => x.Id == receipt.Id);
    }

    private async Task RefreshReceiptsAsync()
    {
        await LoadAsync();
    }

    private async Task RetryReceiptAsync(GoodsReceipt receipt)
    {
        _pageProblem = null;
        _success = null;
        _retryingReceiptId = receipt.Id;

        var result = await Api.PostAsync<GoodsReceipt>(
            $"goods-receipts/{receipt.Id}/post",
            idempotencyKey: NewKey("goods_receipt_post"));

        _retryingReceiptId = null;

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _success = UiText.T("Goods receipt {0} posted.", result.Value.Number);
        await LoadAsync();
        _selectedReceipt = _goodsReceipts.FirstOrDefault(x => x.Id == receipt.Id);
    }

    private void BeginReverse(GoodsReceipt receipt)
    {
        _reverseProblem = null;
        _reverseReason = "";
        _reversingReceipt = receipt;
    }

    private void CancelReverse()
    {
        if (_reverseBusy)
        {
            return;
        }

        _reversingReceipt = null;
        _reverseReason = "";
        _reverseProblem = null;
    }

    private async Task ReverseReceiptAsync()
    {
        if (_reversingReceipt is not { } receipt)
        {
            return;
        }

        _reverseProblem = null;

        if (string.IsNullOrWhiteSpace(_reverseReason))
        {
            _reverseProblem = new ApiProblem(
                "WEB_FIELD_REQUIRED",
                UiText.T("Enter a reason for the reversal."),
                400,
                new Dictionary<string, string> { ["reason"] = UiText.T("Required.") });
            return;
        }

        _reverseBusy = true;

        var result = await Api.PostAsync<GoodsReceipt>(
            $"goods-receipts/{receipt.Id}/reverse",
            new { reason = _reverseReason.Trim() },
            idempotencyKey: NewKey("goods_receipt_reverse"));

        _reverseBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _reverseProblem = result.Problem;
            return;
        }

        _reversingReceipt = null;
        _reverseReason = "";
        _success = UiText.T("Goods receipt {0} reversed.", result.Value.Number);
        await LoadAsync();
        _selectedReceipt = _goodsReceipts.FirstOrDefault(x => x.Id == receipt.Id);
    }

    private string OrderNumber(Guid orderId) =>
        _orders.FirstOrDefault(x => x.Id == orderId)?.DocumentNumber ?? ShortId(orderId);

    private string WarehouseCode(Guid warehouseId) =>
        _warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? ShortId(warehouseId);

    private string LocationCode(Guid? locationId) =>
        locationId is { } id ? _receiptLocations.FirstOrDefault(x => x.Id == id)?.Code ?? ShortId(id) : UiText.T("Warehouse default");

    private IReadOnlyList<DocumentFlow.Step> ReceiptFlow(GoodsReceipt receipt)
    {
        var steps = new List<DocumentFlow.Step>();
        var order = _orders.FirstOrDefault(x => x.Id == receipt.PurchaseOrderId);

        if (order is null)
        {
            steps.Add(new(UiText.T("Purchase order"), OrderNumber(receipt.PurchaseOrderId), Lucide.ShoppingCart, Muted: true));
        }
        else
        {
            AddPurchaseOrderSourceStep(steps, order);
            steps.Add(new(UiText.T("Purchase order"), order.DocumentNumber, Lucide.ShoppingCart, order.Status, PurchaseOrderHref(order)));
        }

        steps.Add(new(UiText.T("Goods receipt"), receipt.Number, Lucide.Inbox, receipt.Status, Current: true));
        steps.Add(new(UiText.T("Supplier invoice"), UiText.T("Payables"), Lucide.Receipt, Href: "/accounting/supplier-invoices"));
        return steps;
    }

    private void AddPurchaseOrderSourceStep(List<DocumentFlow.Step> steps, PurchaseOrder order)
    {
        if (order.Source is { Type: "purchase_requisition", DocumentId: var documentId } source)
        {
            var requisition = _requisitions.FirstOrDefault(x => x.Id == documentId);
            steps.Add(new(UiText.T("Requisition"), requisition?.DocumentNumber ?? Display.Text(source.DocumentNumber), Lucide.Clipboard, requisition?.Status, RequisitionHref(order.LegalEntityId, documentId)));
        }
        else if (order.Source is { } otherSource)
        {
            steps.Add(new(UiText.T("Source"), Display.Text(otherSource.DocumentNumber), Lucide.FileText, Muted: true));
        }
        else
        {
            steps.Add(new(UiText.T("Source"), UiText.T("Direct order"), Lucide.FileText, Muted: true));
        }
    }

    private static string RequisitionHref(Guid legalEntityId, Guid requisitionId) =>
        $"/procurement/requisitions?entity={legalEntityId}&requisition={requisitionId}";

    private static string PurchaseOrderHref(PurchaseOrder order) =>
        $"/procurement/orders?entity={order.LegalEntityId}&order={order.Id}";

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";
}
