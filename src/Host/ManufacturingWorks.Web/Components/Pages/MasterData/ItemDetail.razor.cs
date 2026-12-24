using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using ManufacturingWorks.Web;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Components.Layout;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class ItemDetail
{
    private static readonly string[] ItemTypes =
    [
        "raw_material", "packaging", "component", "semi_finished",
        "finished_good", "consumable", "service", "non_stock",
    ];

    private sealed record SettingsRow(LegalEntity Entity, ItemCompanySettings? Settings);

    private bool _canManage => Session.HasPermission("masterdata.item.manage");

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _problem;
    private string? _success;
    private Item? _item;
    private List<SettingsRow> _rows = [];
    private List<StockBalanceRow> _balances = [];
    private List<Warehouse> _warehouses = [];
    private List<Uom> _uoms = [];
    private List<ItemCategory> _categories = [];
    private List<ItemBarcode> _barcodes = [];
    private string _barcodeType = "gtin-13";
    private string _barcodeValue = "";
    private bool _barcodePrimary;
    private bool _barcodeBusy;

    private bool _editingIdentity;
    private string _editName = "";
    private string _editDescription = "";
    private string _editItemType = "";
    private string _editBaseUom = "";
    private Guid? _editCategoryId;
    private int? _editShelfLifeDays;

    private bool _editingTracking;
    private string _editTrackingPolicy = "none";
    private bool _editTrackingExpiry;

    private sealed record StockRow(string Label, IReadOnlyList<DistributionBar.Segment> Segments)
    {
        public decimal Total => Segments.Sum(segment => segment.Count);
    }

    private IReadOnlyList<StockRow> StockByWarehouse =>
        _balances
            .GroupBy(balance => balance.WarehouseId)
            .Select(group => new StockRow(
                _warehouses.FirstOrDefault(warehouse => warehouse.Id == group.Key)?.Code ?? group.Key.ToString()[..8],
                group.GroupBy(balance => balance.StockStatus)
                    .Select(status => (Key: status.Key, Amount: status.Sum(balance => balance.Quantity.Amount)))
                    .Where(status => status.Amount != 0)
                    .OrderBy(status => status.Key, StringComparer.Ordinal)
                    .Select(status => new DistributionBar.Segment(
                        Display.Label(status.Key),
                        status.Amount,
                        StatusTone(status.Key)))
                    .ToArray()))
            .Where(row => row.Total > 0)
            .OrderByDescending(row => row.Total)
            .ToArray();

    private IReadOnlyList<string> StockStatuses =>
        _balances
            .Where(balance => balance.Quantity.Amount > 0)
            .Select(balance => balance.StockStatus)
            .Distinct()
            .OrderBy(status => status, StringComparer.Ordinal)
            .ToArray();

    private string QuantityText(decimal amount) =>
        $"{amount.ToString("#,##0.######", CultureInfo.InvariantCulture)} {_item?.BaseUom}";

    private static string StatusDetail(StockRow row) =>
        string.Join(" · ", row.Segments.Select(segment =>
            $"{segment.Label} {segment.Count.ToString("0.##", CultureInfo.InvariantCulture)}"));

    private static string StatusTone(string status) => status switch
    {
        "available" => "ok",
        "quality_hold" or "reserved" => "warn",
        "blocked" or "scrapped" => "danger",
        "in_transit" => "accent",
        _ => "muted"
    };

    [Parameter] public Guid ItemId { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadAsync();
        _loading = false;
    }

    private async Task LoadAsync()
    {
        var item = await Api.GetAsync<ItemRead>($"items/{ItemId}");

        if (!item.Ok || item.Value is null)
        {
            _problem = item.Problem;
            return;
        }

        _item = item.Value.Item;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _problem = entities.Problem;
            return;
        }

        var categories = await Api.GetAllAsync<ItemCategory>("item-categories");

        if (categories.Ok && categories.Value is not null)
        {
            _categories = categories.Value;
        }

        var barcodes = await Api.GetAsync<List<ItemBarcode>>($"items/{ItemId}/barcodes");

        if (barcodes.Ok && barcodes.Value is not null)
        {
            _barcodes = barcodes.Value;
        }

        var uoms = await Api.GetAllAsync<Uom>("uoms");

        if (uoms.Ok && uoms.Value is not null)
        {
            _uoms = uoms.Value;
        }

        var rows = new List<SettingsRow>();

        foreach (var entity in entities.Value)
        {
            var read = await Api.GetAsync<ItemRead>($"items/{ItemId}?legalEntityId={entity.Id}");

            if (!read.Ok || read.Value is null)
            {
                _problem = read.Problem;
                return;
            }

            rows.Add(new SettingsRow(entity, read.Value.Settings));
        }

        _rows = rows;
        await LoadStockAsync();
    }

    private async Task LoadStockAsync()
    {
        if (!Session.HasPermission("inventory.stock.read"))
        {
            return;
        }

        var warehouses = await Api.GetAllAsync<Warehouse>("warehouses");

        if (warehouses.Ok && warehouses.Value is not null)
        {
            _warehouses = warehouses.Value;
        }

        foreach (var row in _rows.Where(row => row.Settings is not null))
        {
            var balances = await Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={row.Entity.Id}&itemId={ItemId}");

            if (balances.Ok && balances.Value is not null)
            {
                _balances.AddRange(balances.Value);
            }
        }
    }

    private async Task ReloadSettingsAsync()
    {
        _success = UiText.T("Company settings saved.");
        await LoadAsync();
    }

    private void StartEditIdentity()
    {
        if (_item is null)
        {
            return;
        }

        _editingTracking = false;
        _editingIdentity = true;
        _editName = _item.Name;
        _editDescription = _item.Description ?? "";
        _editItemType = _item.ItemType;
        _editBaseUom = _item.BaseUom;
        _editCategoryId = _item.CategoryId;
        _editShelfLifeDays = _item.ShelfLifeDays;
        _problem = null;
        _success = null;
    }

    private void CancelEditIdentity()
    {
        _editingIdentity = false;
    }

    private async Task SaveIdentityAsync()
    {
        if (_item is null)
        {
            return;
        }

        _busy = true;
        _problem = null;
        _success = null;

        var result = await Api.PatchAsync<Item>(
            $"items/{_item.Id}",
            new
            {
                name = _editName.Trim(),
                description = _editDescription.Trim(),
                itemType = _editItemType,
                baseUom = _editBaseUom.Trim(),
                categoryId = ApiNull.Guid(_editCategoryId),
                shelfLifeDays = _editShelfLifeDays,
            },
            _item.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _editingIdentity = false;
        _success = UiText.T("Item {0} updated.", result.Value.Code);
        await LoadAsync();
    }

    private void StartEditTracking()
    {
        if (_item is null)
        {
            return;
        }

        _editingIdentity = false;
        _editingTracking = true;
        _editTrackingPolicy = _item.TrackingPolicy;
        _editTrackingExpiry = _item.ExpiryRequired;
        _problem = null;
        _success = null;
    }

    private void CancelEditTracking()
    {
        _editingTracking = false;
    }

    private async Task SaveTrackingAsync()
    {
        if (_item is null)
        {
            return;
        }

        _busy = true;
        _problem = null;
        _success = null;

        var result = await Api.PostAsync<Item>(
            $"items/{_item.Id}/tracking-policy",
            new
            {
                trackingPolicy = _editTrackingPolicy,
                expiryRequired = _editTrackingPolicy == "lot" && _editTrackingExpiry,
            },
            ifMatch: _item.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _editingTracking = false;
        _success = UiText.T("Tracking policy for {0} updated.", result.Value.Code);
        await LoadAsync();
    }

    private async Task AddBarcodeAsync()
    {
        if (_item is null || string.IsNullOrWhiteSpace(_barcodeValue))
        {
            _problem = new ApiProblem("WEB_BARCODE_REQUIRED", UiText.T("Enter or scan a barcode value."), 400, new Dictionary<string, string> { ["value"] = UiText.T("Required.") });
            return;
        }

        _barcodeBusy = true;
        _problem = null;
        _success = null;

        var result = await Api.PostAsync<ItemBarcode>(
            $"items/{_item.Id}/barcodes",
            new
            {
                type = _barcodeType,
                value = _barcodeValue.Trim(),
                isPrimary = _barcodePrimary,
            });

        _barcodeBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _success = UiText.T("Barcode {0} added to {1}.", result.Value.Value, _item.Code);
        _barcodeValue = "";
        _barcodePrimary = false;
        await LoadAsync();
    }

    private async Task RemoveBarcodeAsync(ItemBarcode barcode)
    {
        if (_item is null)
        {
            return;
        }

        _barcodeBusy = true;
        _problem = null;
        _success = null;

        var result = await Api.DeleteAsync($"items/{_item.Id}/barcodes/{barcode.Id}");

        _barcodeBusy = false;

        if (!result.Ok)
        {
            _problem = result.Problem;
            return;
        }

        _success = UiText.T("Barcode {0} removed.", barcode.Value);
        await LoadAsync();
    }

    private string CategoryLabel(Guid? categoryId) =>
        categoryId is { } id
            ? _categories.FirstOrDefault(category => category.Id == id) is { } category
                ? $"{category.Code} · {category.Name}"
                : id.ToString()[..8]
            : UiText.T("None");

    private async Task DeactivateAsync()
    {
        if (_item is null)
        {
            return;
        }

        _busy = true;
        _problem = null;
        _success = null;

        var result = await Api.PostAsync<Item>($"items/{_item.Id}/deactivate", ifMatch: _item.Version);

        _busy = false;

        if (!result.Ok)
        {
            _problem = result.Problem;
            return;
        }

        _success = UiText.T("Item {0} deactivated.", _item.Code);
        await LoadAsync();
    }
}
