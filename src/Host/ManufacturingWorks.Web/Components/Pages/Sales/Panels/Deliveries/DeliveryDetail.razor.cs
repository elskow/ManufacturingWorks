using System.Globalization;
using System.Net;
using System.Text;
using Blazicons;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Deliveries;

public partial class DeliveryDetail
{
    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public DeliveryRequest Delivery { get; set; } = default!;

    [Parameter] public IReadOnlyList<SalesOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<StorageLocation> Locations { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<CustomerInvoiceRequest> InvoiceRequests { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public ApiProblem? Problem { get; set; }

    [Parameter] public EventCallback<DeliveryRequest> OnConfirm { get; set; }

    [Parameter] public EventCallback<DeliveryRequest> OnCancel { get; set; }

    [Parameter] public EventCallback OnRefresh { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    private static readonly string[] DeliveryProgressSteps = ["Open", "Picked", "Packed", "Shipped"];

    private bool _canDelivery => Session.HasPermission("sales.delivery.manage");

    private List<SalesPickTask> _pickTasks = [];
    private SalesPickTask? _pickTask;
    private DeliveryPacking? _packing;
    private readonly Dictionary<Guid, string> _pickInputs = [];
    private readonly Dictionary<Guid, string> _packContentInputs = [];
    private ApiProblem? _localProblem;
    private string? _success;
    private bool _localBusy;
    private Guid? _appliedDeliveryId;
    private int _appliedVersion;
    private bool _instructionsInitialized;
    private string _shippingInstructions = "";
    private string _carrier = "";
    private string _trackingNumber = "";
    private string _specialHandling = "";
    private bool _showPackForm;
    private Guid? _packEditingId;
    private int? _packEditingVersion;
    private string _packType = "carton";
    private string _packQuantity = "1";
    private string _packGrossWeight = "";
    private string _packDimensions = "";
    private bool _loadingFulfillment;

    private bool IsPickActive => _pickTask?.Status is "open" or "in_progress";

    private Task ApplyPickScanAsync(ItemScanMatch match)
    {
        _localProblem = null;
        _success = null;

        var line = _pickTask?.Lines.FirstOrDefault(candidate => candidate.ItemId == match.Item.Id);

        if (line is null)
        {
            _localProblem = new ApiProblem(
                "WEB_SCAN_NOT_ON_PICK_TASK",
                $"{match.Item.Code} {match.Item.Name} is not on this pick task.",
                409,
                new Dictionary<string, string> { ["itemId"] = match.Item.Code });
            return Task.CompletedTask;
        }

        var remaining = ParseDecimal(line.Quantity.Value) - ParseDecimal(line.PickedQuantity.Value);

        if (remaining <= 0)
        {
            _localProblem = new ApiProblem(
                "WEB_SCAN_PICK_COMPLETE",
                $"{match.Item.Code} {match.Item.Name} is already fully picked.",
                409,
                new Dictionary<string, string> { ["itemId"] = match.Item.Code });
            return Task.CompletedTask;
        }

        _pickInputs[line.Id] = remaining.ToString("0.######", CultureInfo.InvariantCulture);
        _success = $"Scanned {match.Item.Code} · pick quantity set to {remaining.ToString("0.######", CultureInfo.InvariantCulture)}.";
        return Task.CompletedTask;
    }

    private Task ApplyPackScanAsync(ItemScanMatch match)
    {
        _localProblem = null;
        _success = null;

        var line = _packing?.Lines.FirstOrDefault(candidate => candidate.ItemId == match.Item.Id);

        if (line is null)
        {
            _localProblem = new ApiProblem(
                "WEB_SCAN_NOT_ON_PACKING_LIST",
                $"{match.Item.Code} {match.Item.Name} is not on this delivery's packing list.",
                409,
                new Dictionary<string, string> { ["itemId"] = match.Item.Code });
            return Task.CompletedTask;
        }

        var remaining = ParseDecimal(line.RemainingQuantity.Value);

        if (remaining <= 0)
        {
            _localProblem = new ApiProblem(
                "WEB_SCAN_PACKING_COMPLETE",
                $"{match.Item.Code} {match.Item.Name} is already fully packed.",
                409,
                new Dictionary<string, string> { ["itemId"] = match.Item.Code });
            return Task.CompletedTask;
        }

        _packContentInputs[line.DeliveryRequestLineId] = remaining.ToString("0.######", CultureInfo.InvariantCulture);
        _success = $"Scanned {match.Item.Code} · pack quantity set to {remaining.ToString("0.######", CultureInfo.InvariantCulture)}.";
        return Task.CompletedTask;
    }

    private bool CanEditInstructions => _canDelivery && Delivery.Status is "open" or "packed_ready" or "packed";

    private bool CanPack => _canDelivery
        && Delivery.Status is "packed_ready" or "packed"
        && _pickTask?.Status == "completed";

    private bool CanShip => _canDelivery && Delivery.Status is "packed_ready" or "packed";

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(Orders, orderId);

    private string WarehouseLabel(Guid warehouseId) => SalesPanelHelpers.WarehouseLabel(Warehouses, warehouseId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private string LocationLabel(Guid locationId) => SalesPanelHelpers.LocationLabel(Locations, locationId);

    private string OptionalLocationLabel(Guid? locationId) =>
        locationId is { } id ? LocationLabel(id) : "—";

    private CustomerInvoiceRequest? InvoiceRequestFor(Guid deliveryId) =>
        InvoiceRequests.FirstOrDefault(x => x.DeliveryRequestId == deliveryId);

    private IReadOnlyList<DocumentFlow.Step> DeliveryFlow(DeliveryRequest delivery)
    {
        var steps = new List<DocumentFlow.Step>();
        var order = Orders.FirstOrDefault(x => x.Id == delivery.SalesOrderId);

        if (order is null)
        {
            steps.Add(new("Sales order", OrderNumber(delivery.SalesOrderId), Lucide.ShoppingCart, Muted: true));
        }
        else
        {
            steps.Add(new("Sales order", order.OrderNumber, Lucide.ShoppingCart, order.Status, SalesPanelHelpers.OrderHref(order)));
        }

        steps.Add(new("Delivery", delivery.DeliveryRequestNumber, Lucide.Truck, delivery.Status, SalesPanelHelpers.DeliveryHref(delivery), Current: true));
        SalesPanelHelpers.AddInvoiceStep(steps, delivery.LegalEntityId, delivery, InvoiceRequests);
        return steps;
    }

    private static int DeliveryProgressIndex(string status) =>
        status switch
        {
            "open" => 0,
            "packed_ready" => 1,
            "packed" => 2,
            "confirmed" or "delivered" => 3,
            _ => -1
        };

    private string PickProgressText()
    {
        if (_pickTask is null)
        {
            return "No pick task";
        }

        var picked = _pickTask.Lines.Sum(line => ParseDecimal(line.PickedQuantity.Value));
        var required = _pickTask.Lines.Sum(line => ParseDecimal(line.Quantity.Value));
        return $"{_pickTask.Number} · {Display.Label(_pickTask.Status)} · {picked.ToString("0.######", CultureInfo.InvariantCulture)} of {required.ToString("0.######", CultureInfo.InvariantCulture)}";
    }

    private string PackProgressText()
    {
        if (_packing is null)
        {
            return "Not loaded";
        }

        if (_packing.PackingComplete)
        {
            return $"Complete · {_packing.Packages.Count} package(s)";
        }

        return _packing.Packages.Count == 0
            ? "Not packed"
            : $"Incomplete · {_packing.Packages.Count} package(s)";
    }

    private string PackContentsSummary(PackRecord pack) =>
        pack.Contents.Count == 0
            ? "—"
            : string.Join(" · ", pack.Contents.Select(content =>
                $"{ItemLabel(content.ItemId)} {Display.Quantity(content.Quantity)}"));

    private string LotSerialLabel(Guid? lotId, Guid? serialId)
    {
        var parts = new List<string>();

        if (lotId is { } lot)
        {
            parts.Add($"Lot {SalesPanelHelpers.ShortId(lot)}");
        }

        if (serialId is { } serial)
        {
            parts.Add($"Serial {SalesPanelHelpers.ShortId(serial)}");
        }

        return parts.Count == 0 ? "—" : string.Join(" · ", parts);
    }

    private static decimal ParseDecimal(string? raw) =>
        decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0m;

    protected override async Task OnParametersSetAsync()
    {
        if (_appliedDeliveryId != Delivery.Id)
        {
            _appliedDeliveryId = Delivery.Id;
            _localProblem = null;
            _success = null;
            _showPackForm = false;
            _pickTask = null;
            _pickTasks = [];
            _packing = null;
            _pickInputs.Clear();
            _packContentInputs.Clear();
            _instructionsInitialized = false;
            _appliedVersion = 0;
        }

        if (!_instructionsInitialized)
        {
            _shippingInstructions = Delivery.ShippingInstructions ?? "";
            _carrier = Delivery.Carrier ?? "";
            _trackingNumber = Delivery.TrackingNumber ?? "";
            _specialHandling = Delivery.SpecialHandling ?? "";
            _instructionsInitialized = true;
        }

        if (_appliedVersion != Delivery.Version)
        {
            _appliedVersion = Delivery.Version;
            await ReloadFulfillmentAsync();
        }
    }

    private async Task ReloadFulfillmentAsync()
    {
        if (_loadingFulfillment)
        {
            return;
        }

        _loadingFulfillment = true;

        try
        {
            var tasks = await Api.GetAllAsync<SalesPickTask>(
                $"sales/pick-tasks?legalEntityId={Delivery.LegalEntityId}&deliveryRequestId={Delivery.Id}");

            if (tasks.Ok && tasks.Value is not null)
            {
                _pickTasks = tasks.Value.OrderByDescending(x => x.CreatedAt).ToList();
                _pickTask = _pickTasks.FirstOrDefault(x => x.Status != "cancelled") ?? _pickTasks.FirstOrDefault();
                _pickInputs.Clear();

                if (_pickTask is not null)
                {
                    foreach (var line in _pickTask.Lines)
                    {
                        var picked = ParseDecimal(line.PickedQuantity.Value);
                        _pickInputs[line.Id] = picked > 0
                            ? picked.ToString("0.######", CultureInfo.InvariantCulture)
                            : "";
                    }
                }
            }
            else if (tasks.Problem is not null)
            {
                _localProblem = tasks.Problem;
            }

            var packing = await Api.GetAsync<DeliveryPacking>($"sales/deliveries/{Delivery.Id}/packing");

            if (packing.Ok)
            {
                _packing = packing.Value;
            }
        }
        finally
        {
            _loadingFulfillment = false;
        }
    }

    private async Task RefreshAsync()
    {
        await ReloadFulfillmentAsync();
        await OnRefresh.InvokeAsync();
    }

    private async Task GeneratePickTaskAsync()
    {
        _localProblem = null;
        _success = null;
        _localBusy = true;

        var result = await Api.PostAsync<SalesPickTask>(
            $"sales/deliveries/{Delivery.Id}/pick-tasks",
            null,
            idempotencyKey: $"web-pick-task:{Delivery.Id}:{Delivery.Version}",
            ifMatch: Delivery.Version);

        _localBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _localProblem = result.Problem;
            return;
        }

        _success = $"Pick task {result.Value.Number} generated.";
        await RefreshAsync();
    }

    private async Task RecordPicksAsync()
    {
        _localProblem = null;
        _success = null;

        if (_pickTask is null)
        {
            return;
        }

        var lines = new List<object>();

        foreach (var line in _pickTask.Lines)
        {
            if (!_pickInputs.TryGetValue(line.Id, out var raw) || string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var normalized = raw.Trim();

            if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0)
            {
                _localProblem = new ApiProblem(
                    "SALES_PICK_QUANTITY_INVALID",
                    "Enter a positive picked quantity for each line you record.",
                    422,
                    new Dictionary<string, string> { ["lines"] = "Positive decimal quantities only." });
                return;
            }

            lines.Add(new
            {
                lineId = line.Id,
                quantity = new { value = normalized, uom = line.Quantity.Uom },
            });
        }

        if (lines.Count == 0)
        {
            _localProblem = new ApiProblem(
                "SALES_PICK_QUANTITY_INVALID",
                "Enter at least one picked quantity to record.",
                422,
                new Dictionary<string, string> { ["lines"] = "At least one picked quantity." });
            return;
        }

        _localBusy = true;

        var result = await Api.PostAsync<SalesPickTask>(
            $"sales/pick-tasks/{_pickTask.Id}/record-picks",
            new { lines },
            ifMatch: _pickTask.Version);

        _localBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _localProblem = result.Problem;
            return;
        }

        _success = $"Picked quantities recorded for {result.Value.Number}.";
        await RefreshAsync();
    }

    private async Task CompletePickTaskAsync()
    {
        _localProblem = null;
        _success = null;

        if (_pickTask is null)
        {
            return;
        }

        _localBusy = true;

        var result = await Api.PostAsync<SalesPickTask>(
            $"sales/pick-tasks/{_pickTask.Id}/complete",
            null,
            ifMatch: _pickTask.Version);

        _localBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _localProblem = result.Problem;
            return;
        }

        _success = $"Pick task {result.Value.Number} completed. Delivery is packed-ready.";
        await RefreshAsync();
    }

    private async Task CancelPickTaskAsync()
    {
        _localProblem = null;
        _success = null;

        if (_pickTask is null)
        {
            return;
        }

        _localBusy = true;

        var result = await Api.PostAsync<SalesPickTask>(
            $"sales/pick-tasks/{_pickTask.Id}/cancel",
            new { reason = "Cancelled from the web console." },
            ifMatch: _pickTask.Version);

        _localBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _localProblem = result.Problem;
            return;
        }

        _success = $"Pick task {result.Value.Number} cancelled.";
        await RefreshAsync();
    }

    private async Task PrintDocumentAsync()
    {
        if (_localBusy)
        {
            return;
        }

        _localProblem = null;
        _success = null;
        _localBusy = true;

        try
        {
            _localProblem = await DocumentPrinter.PrintAsync(Api, JS, $"deliveries/{Delivery.Id}/document");
            _success = _localProblem is null ? "Opened printable delivery note." : null;
        }
        finally
        {
            _localBusy = false;
        }
    }

    private async Task PrintPickListAsync()
    {
        _localProblem = null;
        _success = null;

        if (_pickTask is null)
        {
            return;
        }

        var html = BuildPickListHtml(_pickTask);
        var opened = await JS.InvokeAsync<bool>("mwShell.printHtml", html);

        if (!opened)
        {
            _localProblem = new ApiProblem(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The browser blocked the print window. Allow pop-ups for this site and try again.",
                400,
                new Dictionary<string, string>());
        }
    }

    private string BuildPickListHtml(SalesPickTask task)
    {
        var builder = new StringBuilder();
        builder.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>");
        builder.Append(WebUtility.HtmlEncode($"Pick list {task.Number}"));
        builder.Append("</title><style>body{font-family:system-ui,-apple-system,Segoe UI,sans-serif;margin:24px;color:#111}table{width:100%;border-collapse:collapse;margin-top:16px}th,td{border:1px solid #bbb;padding:6px 8px;text-align:left;font-size:13px}th{background:#f2f2f2}td.num{text-align:right;font-variant-numeric:tabular-nums}h1{font-size:20px;margin:0 0 8px}p{margin:2px 0;font-size:13px}</style></head><body>");
        builder.Append("<h1>").Append(WebUtility.HtmlEncode($"Pick list {task.Number}")).Append("</h1>");
        builder.Append("<p>").Append(WebUtility.HtmlEncode($"Delivery request {Delivery.DeliveryRequestNumber} · Sales order {OrderNumber(Delivery.SalesOrderId)}")).Append("</p>");
        builder.Append("<p>").Append(WebUtility.HtmlEncode($"Warehouse {WarehouseLabel(Delivery.WarehouseId)} · Ship date {Delivery.ShipDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}")).Append("</p>");
        builder.Append("<table><thead><tr><th>Line</th><th>Item</th><th>Location</th><th>Lot / serial</th><th>Required</th><th>Picked</th></tr></thead><tbody>");

        foreach (var line in task.Lines.OrderBy(x => x.LineNumber))
        {
            builder.Append("<tr>");
            builder.Append("<td>").Append(line.LineNumber.ToString(CultureInfo.InvariantCulture)).Append("</td>");
            builder.Append("<td>").Append(WebUtility.HtmlEncode(ItemLabel(line.ItemId))).Append("</td>");
            builder.Append("<td>").Append(WebUtility.HtmlEncode(OptionalLocationLabel(line.StorageLocationId))).Append("</td>");
            builder.Append("<td>").Append(WebUtility.HtmlEncode(LotSerialLabel(line.LotId, line.SerialId))).Append("</td>");
            builder.Append("<td class=\"num\">").Append(WebUtility.HtmlEncode(Display.Quantity(line.Quantity))).Append("</td>");
            builder.Append("<td class=\"num\">").Append(WebUtility.HtmlEncode(Display.Quantity(line.PickedQuantity))).Append("</td>");
            builder.Append("</tr>");
        }

        builder.Append("</tbody></table>");
        builder.Append("<p style=\"margin-top:24px\">Picked by: ____________________</p>");
        builder.Append("<p>Checked by: ____________________</p>");
        builder.Append("</body></html>");
        return builder.ToString();
    }

    private async Task SaveInstructionsAsync()
    {
        _localProblem = null;
        _success = null;
        _localBusy = true;

        var result = await Api.PutAsync<DeliveryRequest>(
            $"sales/deliveries/{Delivery.Id}/instructions",
            new
            {
                shippingInstructions = _shippingInstructions,
                carrier = _carrier,
                trackingNumber = _trackingNumber,
                specialHandling = _specialHandling,
            },
            ifMatch: Delivery.Version);

        _localBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _localProblem = result.Problem;
            return;
        }

        _shippingInstructions = result.Value.ShippingInstructions ?? "";
        _carrier = result.Value.Carrier ?? "";
        _trackingNumber = result.Value.TrackingNumber ?? "";
        _specialHandling = result.Value.SpecialHandling ?? "";
        _success = "Delivery instructions saved.";
        await RefreshAsync();
    }

    private void OpenNewPack()
    {
        _localProblem = null;
        _success = null;
        _showPackForm = true;
        _packEditingId = null;
        _packEditingVersion = null;
        _packType = "carton";
        _packQuantity = "1";
        _packGrossWeight = "";
        _packDimensions = "";
        _packContentInputs.Clear();

        foreach (var line in _packing?.Lines ?? [])
        {
            var remaining = ParseDecimal(line.RemainingQuantity.Value);
            _packContentInputs[line.DeliveryRequestLineId] = remaining > 0
                ? remaining.ToString("0.######", CultureInfo.InvariantCulture)
                : "";
        }
    }

    private void OpenEditPack(PackRecord pack)
    {
        _localProblem = null;
        _success = null;
        _showPackForm = true;
        _packEditingId = pack.Id;
        _packEditingVersion = pack.Version;
        _packType = pack.PackageType;
        _packQuantity = ParseDecimal(pack.Quantity.Value).ToString("0.######", CultureInfo.InvariantCulture);
        _packGrossWeight = pack.GrossWeight?.ToString("0.######", CultureInfo.InvariantCulture) ?? "";
        _packDimensions = pack.Dimensions ?? "";
        _packContentInputs.Clear();

        foreach (var line in _packing?.Lines ?? [])
        {
            var packed = pack.Contents
                .Where(content => content.DeliveryRequestLineId == line.DeliveryRequestLineId)
                .Sum(content => ParseDecimal(content.Quantity.Value));
            _packContentInputs[line.DeliveryRequestLineId] = packed > 0
                ? packed.ToString("0.######", CultureInfo.InvariantCulture)
                : "";
        }
    }

    private void ClosePackForm()
    {
        _showPackForm = false;
        _localProblem = null;
    }

    private async Task SavePackAsync()
    {
        _localProblem = null;
        _success = null;

        if (_packing is null)
        {
            return;
        }

        var contents = new List<object>();

        foreach (var line in _packing.Lines)
        {
            if (!_packContentInputs.TryGetValue(line.DeliveryRequestLineId, out var raw)
                || string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var normalized = raw.Trim();

            if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0)
            {
                _localProblem = new ApiProblem(
                    "SALES_PACKING_INVALID",
                    "Enter positive packed quantities for the content lines.",
                    422,
                    new Dictionary<string, string> { ["packages.contents.quantity"] = "Greater than zero." });
                return;
            }

            contents.Add(new
            {
                deliveryRequestLineId = line.DeliveryRequestLineId,
                quantity = new { value = normalized, uom = line.RequestedQuantity.Uom },
            });
        }

        if (contents.Count == 0)
        {
            _localProblem = new ApiProblem(
                "SALES_PACKING_INVALID",
                "A package requires at least one content line quantity.",
                422,
                new Dictionary<string, string> { ["packages.contents"] = "At least one content line." });
            return;
        }

        object package = _packEditingId is { } packageId
            ? new
            {
                id = packageId,
                version = _packEditingVersion,
                packageType = _packType,
                quantity = _packQuantity,
                grossWeight = string.IsNullOrWhiteSpace(_packGrossWeight) ? null : _packGrossWeight,
                dimensions = string.IsNullOrWhiteSpace(_packDimensions) ? null : _packDimensions,
                contents,
            }
            : new
            {
                packageType = _packType,
                quantity = _packQuantity,
                grossWeight = string.IsNullOrWhiteSpace(_packGrossWeight) ? null : _packGrossWeight,
                dimensions = string.IsNullOrWhiteSpace(_packDimensions) ? null : _packDimensions,
                contents,
            };

        _localBusy = true;

        var result = await Api.PostAsync<DeliveryPacking>(
            $"sales/deliveries/{Delivery.Id}/packing",
            new { packages = new[] { package } },
            ifMatch: Delivery.Version);

        _localBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _localProblem = result.Problem;
            return;
        }

        _packing = result.Value;
        _showPackForm = false;
        _success = result.Value.PackingComplete
            ? "Packing recorded; the delivery is fully packed."
            : "Packing recorded.";
        await RefreshAsync();
    }

    private async Task ShipDeliveryAsync()
    {
        _localProblem = null;
        _success = null;
        _localBusy = true;

        var result = await Api.PostAsync<DeliveryRequest>(
            $"sales/deliveries/{Delivery.Id}/ship",
            null,
            idempotencyKey: $"web-delivery-ship:{Delivery.Id}:{Delivery.Version}",
            ifMatch: Delivery.Version);

        _localBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _localProblem = result.Problem;
            return;
        }

        _success = string.IsNullOrWhiteSpace(result.Value.InvoiceNumber)
            ? $"Delivery {result.Value.DeliveryRequestNumber} shipped."
            : $"Delivery {result.Value.DeliveryRequestNumber} shipped; invoice {result.Value.InvoiceNumber} created.";
        await RefreshAsync();
    }
}
