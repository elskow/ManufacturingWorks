using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class SupplierPrices
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<LegalEntity> _entities = [];
    private List<BusinessPartner> _suppliers = [];
    private List<Item> _items = [];
    private List<Uom> _uoms = [];
    private List<Currency> _currencies = [];
    private Guid? _entityId;
    private List<SupplierItemPrice> _prices = [];

    private Guid? _newSupplierId;
    private Guid? _newItemId;
    private string _newUomCode = "";
    private string _newCurrencyCode = "";
    private string _newUnitPrice = "";
    private string _newEffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _newEffectiveTo = "";
    private Guid? _editingPriceId;

    private bool _canManage => Session.HasPermission("masterdata.item.manage");

    private LegalEntity? SelectedEntity => _entities.FirstOrDefault(x => x.Id == _entityId);

    private IReadOnlyList<Item> SelectableItems =>
        _items
            .Where(x => x.IsActive || x.Id == _newItemId)
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<Uom> SelectableUoms =>
        _uoms
            .Where(x => x.IsActive)
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<Currency> SelectableCurrencies =>
        _currencies
            .Where(x => x.IsActive || string.Equals(x.Code, _newCurrencyCode, StringComparison.Ordinal))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            _loading = false;
            return;
        }

        await LoadAsync();
        _loading = false;
    }

    private async Task LoadAsync()
    {
        _pageProblem = null;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value.ToList();

        if (_entityId is null)
        {
            _entityId = await Scope.ResolveAsync(_entities.Where(x => x.Status == "active").ToList());
        }

        await LoadCatalogAsync();

        if (_entityId is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_newCurrencyCode))
        {
            _newCurrencyCode = SelectedEntity?.BaseCurrency ?? "";
        }

        await LoadEntityDataAsync();
    }

    private async Task LoadCatalogAsync()
    {
        if (_items.Count == 0)
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (items.Ok && items.Value is not null)
            {
                _items = items.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
            }
        }

        if (_uoms.Count == 0)
        {
            var uoms = await Api.GetAllAsync<Uom>("uoms");

            if (uoms.Ok && uoms.Value is not null)
            {
                _uoms = uoms.Value.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
            }
        }

        if (_currencies.Count == 0)
        {
            var currencies = await Api.GetAllAsync<Currency>("currencies");

            if (currencies.Ok && currencies.Value is not null)
            {
                _currencies = currencies.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
            }
        }
    }

    private async Task LoadEntityDataAsync()
    {
        if (_entityId is not { } entityId)
        {
            _suppliers = [];
            _prices = [];
            return;
        }

        _pageProblem = null;

        var suppliers = await Api.GetAllAsync<BusinessPartner>($"business-partners?legalEntityId={entityId}&supplier=true");

        if (!suppliers.Ok || suppliers.Value is null)
        {
            _pageProblem = suppliers.Problem;
            _suppliers = [];
        }
        else
        {
            _suppliers = suppliers.Value.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
        }

        var prices = await Api.GetAllAsync<SupplierItemPrice>($"supplier-item-prices?legalEntityId={entityId}");

        if (!prices.Ok || prices.Value is null)
        {
            _pageProblem = prices.Problem;
            _prices = [];
            return;
        }

        _prices = prices.Value
            .OrderByDescending(x => x.EffectiveFrom)
            .ThenBy(x => SupplierLabel(x.SupplierId), StringComparer.Ordinal)
            .ToList();
    }

    private async Task EntityChangedAsync()
    {
        _success = null;
        _actionProblem = null;
        _editingPriceId = null;
        _newSupplierId = null;
        _newItemId = null;
        _newUomCode = "";
        _newCurrencyCode = SelectedEntity?.BaseCurrency ?? "";
        Scope.Remember(_entityId);
        await LoadEntityDataAsync();
    }

    private void StartEditPrice(SupplierItemPrice price)
    {
        _actionProblem = null;
        _success = null;
        _editingPriceId = price.Id;
        _newSupplierId = price.SupplierId;
        _newItemId = price.ItemId;
        _newUomCode = price.UomCode;
        _newCurrencyCode = price.CurrencyCode;
        _newUnitPrice = price.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture);
        _newEffectiveFrom = price.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _newEffectiveTo = price.EffectiveTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
    }

    private void CancelEditPrice()
    {
        _editingPriceId = null;
        _newSupplierId = null;
        _newItemId = null;
        _newUomCode = "";
        _newCurrencyCode = SelectedEntity?.BaseCurrency ?? "";
        _newUnitPrice = "";
        _newEffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _newEffectiveTo = "";
    }

    private async Task CreatePriceAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_entityId is not { } entityId || SelectedEntity is null)
        {
            _actionProblem = FieldProblem("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        if (_newSupplierId is not { } supplierId)
        {
            _actionProblem = FieldProblem("supplierId", UiText.T("Choose a supplier."));
            return;
        }

        if (_newItemId is not { } itemId)
        {
            _actionProblem = FieldProblem("itemId", UiText.T("Choose an item."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_newCurrencyCode))
        {
            _actionProblem = FieldProblem("currencyCode", UiText.T("Choose an active currency."));
            return;
        }

        if (!decimal.TryParse(_newUnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var unitPrice)
            || unitPrice <= 0m)
        {
            _actionProblem = FieldProblem("unitPrice", UiText.T("Enter a unit price greater than zero."));
            return;
        }

        if (!DateOnly.TryParseExact(_newEffectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
        {
            _actionProblem = FieldProblem("effectiveFrom", UiText.T("Choose an effective-from date."));
            return;
        }

        DateOnly? effectiveTo = null;

        if (!string.IsNullOrWhiteSpace(_newEffectiveTo))
        {
            if (!DateOnly.TryParseExact(_newEffectiveTo.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
            {
                _actionProblem = FieldProblem("effectiveTo", UiText.T("Choose a valid effective-to date, or leave it blank."));
                return;
            }

            effectiveTo = parsedTo;
        }

        if (effectiveTo is { } end && end < effectiveFrom)
        {
            _actionProblem = FieldProblem("effectiveTo", UiText.T("The effective-to date cannot precede the effective-from date."));
            return;
        }

        _busy = true;

        object effectiveToValue = effectiveTo is { } endTo
            ? endTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : ApiNull.Value;
        ApiResponse<SupplierItemPrice> result;

        if (_editingPriceId is { } editingId)
        {
            var existing = _prices.FirstOrDefault(x => x.Id == editingId);

            if (existing is null)
            {
                _busy = false;
                _actionProblem = FieldProblem("supplierItemPriceId", UiText.T("The supplier price no longer exists."));
                return;
            }

            result = await Api.PatchAsync<SupplierItemPrice>(
                $"supplier-item-prices/{editingId}",
                new
                {
                    supplierId,
                    itemId,
                    uomCode = string.IsNullOrWhiteSpace(_newUomCode) ? null : _newUomCode,
                    unitPrice,
                    currencyCode = _newCurrencyCode,
                    effectiveFrom = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    effectiveTo = effectiveToValue,
                    isActive = existing.IsActive,
                },
                existing.Version);
        }
        else
        {
            result = await Api.PostAsync<SupplierItemPrice>(
                "supplier-item-prices",
                new
                {
                    legalEntityId = entityId,
                    supplierId,
                    itemId,
                    uomCode = string.IsNullOrWhiteSpace(_newUomCode) ? null : _newUomCode,
                    unitPrice,
                    currencyCode = _newCurrencyCode,
                    effectiveFrom = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    effectiveTo = effectiveToValue,
                    isActive = true,
                });
        }

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = _editingPriceId is null
            ? UiText.T("Supplier price created for {0} at {1} {2} per {3}.", ItemLabel(result.Value.ItemId), result.Value.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture), result.Value.CurrencyCode, result.Value.UomCode)
            : UiText.T("Supplier price updated for {0} at {1} {2} per {3}.", ItemLabel(result.Value.ItemId), result.Value.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture), result.Value.CurrencyCode, result.Value.UomCode);
        _editingPriceId = null;
        _newSupplierId = null;
        _newItemId = null;
        _newUomCode = "";
        _newUnitPrice = "";
        _newEffectiveTo = "";
        await LoadEntityDataAsync();
    }

    private async Task ReactivatePriceAsync(SupplierItemPrice price)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PatchAsync<SupplierItemPrice>(
            $"supplier-item-prices/{price.Id}",
            new { isActive = true },
            price.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Supplier price for {0} reactivated.", ItemLabel(result.Value.ItemId));
        await LoadEntityDataAsync();
    }

    private async Task DeactivatePriceAsync(SupplierItemPrice price)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PatchAsync<SupplierItemPrice>(
            $"supplier-item-prices/{price.Id}/deactivate",
            new { },
            price.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Supplier price for {0} deactivated.", ItemLabel(result.Value.ItemId));
        await LoadEntityDataAsync();
    }

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString()[..8] : $"{item.Code} · {item.Name}";
    }

    private string SupplierLabel(Guid supplierId)
    {
        var supplier = _suppliers.FirstOrDefault(x => x.Id == supplierId);
        return supplier is null ? supplierId.ToString()[..8] : $"{supplier.Code} · {supplier.Name}";
    }

    private string ItemBaseUom()
    {
        if (_newItemId is not { } itemId)
        {
            return "";
        }

        return _items.FirstOrDefault(x => x.Id == itemId)?.BaseUom ?? "";
    }

    private static string StatusLabel(bool active) => active ? UiText.T("Active") : UiText.T("Inactive");

    private static string StatusClass(bool active) =>
        active
            ? "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-success-line bg-success-bg text-success"
            : "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-line bg-surface-2 text-muted";

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
