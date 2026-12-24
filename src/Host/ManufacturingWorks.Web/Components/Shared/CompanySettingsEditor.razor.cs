using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class CompanySettingsEditor
{
    private bool _purchasable = true;
    private bool _sellable;
    private bool _stockManaged = true;
    private string _taxCode = "";
    private string _purchasingUom = "";
    private string _purchasingTaxCode = "";
    private string _buyerGroup = "";
    private string _salesUom = "";
    private Guid? _priceListId;
    private string _salesTaxCode = "";
    private Guid? _defaultWarehouseId;
    private Guid? _defaultStorageLocationId;
    private string _receiptStockStatus = "";
    private string _baseSalesPrice = "";
    private string _safetyStock = "";
    private string _minimumOrder = "";
    private string _lotMultiple = "";
    private string _basePurchasePrice = "";
    private List<Uom> _uoms = [];
    private List<TaxCode> _taxCodes = [];
    private List<PriceList> _priceLists = [];
    private List<Warehouse> _warehouses = [];
    private List<StorageLocation> _locations = [];
    private Guid? _loadedEntityId;
    private bool _busy;
    private string? _message;
    private ApiProblem? _problem;

    private Item? _boundItem;
    private LegalEntity? _boundEntity;
    private ItemCompanySettings? _boundSettings;

    [Parameter] public Item Item { get; set; } = default!;

    [Parameter] public LegalEntity Entity { get; set; } = default!;

    [Parameter] public ItemCompanySettings? Settings { get; set; }

    [Parameter] public EventCallback OnSaved { get; set; }

    protected override async Task OnParametersSetAsync()
    {
        if (_boundItem == Item && _boundEntity == Entity && _boundSettings == Settings)
        {
            return;
        }

        var entityChanged = _boundEntity != Entity;
        _boundItem = Item;
        _boundEntity = Entity;
        _boundSettings = Settings;

        _purchasable = Settings?.Purchasable ?? true;
        _sellable = Settings?.Sellable ?? false;
        _stockManaged = Settings?.StockManaged ?? true;
        _taxCode = Settings?.DefaultTaxCode ?? "";
        _purchasingUom = Settings?.PurchasingUomCode ?? "";
        _purchasingTaxCode = Settings?.PurchasingTaxCode ?? "";
        _buyerGroup = Settings?.BuyerGroup ?? "";
        _salesUom = Settings?.SalesUomCode ?? "";
        _priceListId = Settings?.PriceListId;
        _salesTaxCode = Settings?.SalesTaxCode ?? "";
        _defaultWarehouseId = Settings?.DefaultWarehouseId;
        _defaultStorageLocationId = Settings?.DefaultStorageLocationId;
        _receiptStockStatus = Settings?.ReceiptStockStatus ?? "";
        _baseSalesPrice = Settings?.BaseSalesPrice?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
        _basePurchasePrice = Settings?.BasePurchasePrice?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
        _safetyStock = Settings?.SafetyStockQuantity?.ToString("0.######", CultureInfo.InvariantCulture) ?? "";
        _minimumOrder = Settings?.MinimumOrderQuantity?.ToString("0.######", CultureInfo.InvariantCulture) ?? "";
        _lotMultiple = Settings?.LotMultipleQuantity?.ToString("0.######", CultureInfo.InvariantCulture) ?? "";

        _message = null;
        _problem = null;

        if (entityChanged || _loadedEntityId != Entity.Id)
        {
            _loadedEntityId = Entity.Id;
            await LoadReferencesAsync(Entity.Id);
        }

        if (_defaultWarehouseId is { } warehouseId)
        {
            await LoadLocationsAsync(warehouseId);
        }
        else
        {
            _locations = [];
        }
    }

    private async Task LoadReferencesAsync(Guid entityId)
    {
        _taxCodes = [];
        _priceLists = [];
        _warehouses = [];
        _locations = [];

        var uoms = await Api.GetAllAsync<Uom>("uoms");

        if (uoms.Ok && uoms.Value is not null)
        {
            _uoms = uoms.Value;
        }

        var taxCodes = await Api.GetAllAsync<TaxCode>($"tax-codes?legalEntityId={entityId}");

        if (taxCodes.Ok && taxCodes.Value is not null)
        {
            _taxCodes = taxCodes.Value.ToList();
        }

        var priceLists = await Api.GetAllAsync<PriceList>($"price-lists?legalEntityId={entityId}");

        if (priceLists.Ok && priceLists.Value is not null)
        {
            _priceLists = priceLists.Value.ToList();
        }

        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={entityId}");

        if (warehouses.Ok && warehouses.Value is not null)
        {
            _warehouses = warehouses.Value.ToList();
        }
    }

    private async Task LoadLocationsAsync(Guid warehouseId)
    {
        var locations = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");
        _locations = locations.Ok && locations.Value is not null ? locations.Value.ToList() : [];
    }

    private async Task WarehouseChangedAsync()
    {
        _defaultStorageLocationId = null;
        _locations = [];

        if (_defaultWarehouseId is { } warehouseId)
        {
            await LoadLocationsAsync(warehouseId);
        }
    }

    private IReadOnlyList<string> TaxCodeOptions(string current)
    {
        var codes = _taxCodes
            .Where(x => x.Active)
            .Select(x => x.Code)
            .ToList();

        if (!string.IsNullOrWhiteSpace(current) && !codes.Contains(current, StringComparer.OrdinalIgnoreCase))
        {
            codes.Insert(0, current);
        }

        return codes;
    }

    private IReadOnlyList<string> UomOptions(string current)
    {
        var codes = _uoms
            .Where(x => x.IsActive)
            .Select(x => x.Code)
            .ToList();

        if (!codes.Contains(Item.BaseUom, StringComparer.OrdinalIgnoreCase))
        {
            codes.Insert(0, Item.BaseUom);
        }

        if (!string.IsNullOrWhiteSpace(current) && !codes.Contains(current, StringComparer.OrdinalIgnoreCase))
        {
            codes.Add(current);
        }

        return codes.OrderBy(code => code, StringComparer.Ordinal).ToList();
    }

    private IEnumerable<PriceList> PriceListOptions(Guid? current) =>
        _priceLists
            .Where(x => x.IsActive || x.Id == current)
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Warehouse> WarehouseOptions(Guid? current) =>
        _warehouses
            .Where(x => x.Status == "active" || x.Id == current)
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<StorageLocation> LocationOptions(Guid? current) =>
        _locations
            .Where(x => x.Status == "active" || x.Id == current)
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private async Task SaveAsync()
    {
        _problem = null;
        _message = null;

        if (!TryOptionalPrice(_baseSalesPrice, out var baseSalesPrice))
        {
            _problem = FieldProblem("baseSalesPrice", UiText.T("Enter a base sales price of zero or more, or leave it blank."));
            return;
        }

        if (!TryOptionalPrice(_basePurchasePrice, out var basePurchasePrice))
        {
            _problem = FieldProblem("basePurchasePrice", UiText.T("Enter a base purchase price of zero or more, or leave it blank."));
            return;
        }

        if (!TryOptionalQuantity(_safetyStock, out var safetyStockQuantity))
        {
            _problem = FieldProblem("safetyStockQuantity", UiText.T("Enter a safety stock quantity of zero or more, or leave it blank."));
            return;
        }

        if (!TryOptionalQuantity(_minimumOrder, out var minimumOrderQuantity))
        {
            _problem = FieldProblem("minimumOrderQuantity", UiText.T("Enter a minimum order quantity of zero or more, or leave it blank."));
            return;
        }

        if (!TryOptionalQuantity(_lotMultiple, out var lotMultipleQuantity))
        {
            _problem = FieldProblem("lotMultipleQuantity", UiText.T("Enter a lot multiple of zero or more, or leave it blank."));
            return;
        }

        _busy = true;

        var result = await Api.PutAsync<ItemCompanySettings>(
            $"items/{Item.Id}/company-settings/{Entity.Id}",
            new
            {
                purchasable = _purchasable,
                sellable = _sellable,
                stockManaged = _stockManaged,
                defaultTaxCode = NullIfEmpty(_taxCode),
                purchasingUomCode = NullIfEmpty(_purchasingUom),
                purchasingTaxCode = NullIfEmpty(_purchasingTaxCode),
                buyerGroup = NullIfEmpty(_buyerGroup),
                salesUomCode = NullIfEmpty(_salesUom),
                priceListId = _priceListId,
                salesTaxCode = NullIfEmpty(_salesTaxCode),
                defaultWarehouseId = _defaultWarehouseId,
                defaultStorageLocationId = _defaultStorageLocationId,
                receiptStockStatus = NullIfEmpty(_receiptStockStatus),
                baseSalesPrice,
                basePurchasePrice,
                safetyStockQuantity,
                minimumOrderQuantity,
                lotMultipleQuantity,
            },
            Settings?.Version);

        _busy = false;

        if (!result.Ok)
        {
            _problem = result.Problem;
            return;
        }

        _message = Settings is null
            ? UiText.T("Settings created for {0}.", Entity.Code)
            : UiText.T("Settings saved for {0}.", Entity.Code);

        await OnSaved.InvokeAsync();
    }

    private static bool TryOptionalQuantity(string raw, out decimal? value)
    {
        value = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            || parsed < 0m)
        {
            return false;
        }

        value = Math.Round(parsed, 6, MidpointRounding.AwayFromZero);
        return true;
    }

    private static bool TryOptionalPrice(string raw, out decimal? value)
    {
        value = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            || parsed < 0m)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Invalid value.") });
}
