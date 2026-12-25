using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Quotations;

public partial class QuotationCreate
{
    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "USD";

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public EventCallback<Quotation> OnCreated { get; set; }

    private Guid? _customerId;
    private string _date = SalesPanelHelpers.Today();
    private string _deliveryDate = SalesPanelHelpers.Today(14);
    private List<QuoteLineDraft> _lines = [new()];
    private Dictionary<string, List<UomConversion>> _conversionCache = [];
    private bool _busy;
    private ApiProblem? _problem;

    private bool CanDiscountOverride => Session.HasPermission("sales.discount.override");

    private IEnumerable<BusinessPartner> Customers =>
        Partners.Where(x => x.IsActive && x.IsCustomer).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Item> SellableItems =>
        Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private decimal QuoteDraftTotal =>
        _lines.Sum(line =>
            SalesPanelHelpers.TryPositive(line.Quantity, out var qty)
            && SalesPanelHelpers.TryNonNegative(line.UnitPrice, out var price)
                ? qty * price
                : 0m);

    private void AddQuoteLine() => _lines.Add(new QuoteLineDraft());

    private void RemoveQuoteLine(QuoteLineDraft line) => _lines.Remove(line);

    private async Task ItemChangedAsync(QuoteLineDraft line, string? value)
    {
        line.ItemId = Guid.TryParse(value, out var itemId) ? itemId : null;
        line.Uom = "";
        line.UomOptions = [];

        if (line.ItemId is not { } selectedId)
        {
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == selectedId);

        if (item is null)
        {
            return;
        }

        line.UomOptions = await SalesPanelHelpers.UomOptionsAsync(Api, _conversionCache, item);
        line.Uom = item.BaseUom;
        await RefreshPreviewAsync(line);
    }

    private async Task RefreshAllPreviewsAsync()
    {
        foreach (var line in _lines)
        {
            await RefreshPreviewAsync(line);
        }
    }

    private async Task UnitPriceChangedAsync(QuoteLineDraft line)
    {
        if (string.IsNullOrWhiteSpace(line.UnitPrice))
        {
            await RefreshPreviewAsync(line);
            return;
        }

        line.PreviewRequest++;
        line.PricePreview = "";
    }

    private async Task RefreshPreviewAsync(QuoteLineDraft line)
    {
        line.PreviewRequest++;
        var requestVersion = line.PreviewRequest;
        line.PricePreview = "";

        if (EntityId is not { } entityId
            || _customerId is not { } customerId
            || line.ItemId is not { } itemId
            || !string.IsNullOrWhiteSpace(line.UnitPrice)
            || !SalesPanelHelpers.TryPositive(line.Quantity, out _)
            || !SalesPanelHelpers.TryDate(_date, out var pricingDate))
        {
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == itemId);

        if (item is null)
        {
            return;
        }

        var uom = string.IsNullOrWhiteSpace(line.Uom) ? item.BaseUom : line.Uom;
        var result = await Api.PreviewSalesPriceAsync(new SalesPricePreviewRequest(
            entityId,
            customerId,
            itemId,
            new QuantityValue(line.Quantity.Trim(), uom),
            uom,
            pricingDate));

        if (requestVersion != line.PreviewRequest)
        {
            return;
        }

        if (!result.Ok || result.Value is null)
        {
            return;
        }

        line.PricePreview = $"{Display.Money(result.Value.UnitPrice)} · {SalesPanelHelpers.PriceSourceLabel(result.Value.PriceSource, result.Value.PriceReferenceId, result.Value.PriceListCode, result.Value.PriceBreakMinimumQuantity)}";
    }

    private async Task CreateQuotationAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_customerId is null)
        {
            _problem = SalesPanelHelpers.Missing("customerId", UiText.T("Choose a customer."));
            return;
        }

        if (!SalesPanelHelpers.TryDate(_date, out var quotationDate) || !SalesPanelHelpers.TryDate(_deliveryDate, out var deliveryDate))
        {
            _problem = SalesPanelHelpers.Missing("quotationDate", UiText.T("Enter dates as yyyy-MM-dd."));
            return;
        }

        var lines = new List<object>();

        foreach (var line in _lines)
        {
            if (line.ItemId is not { } itemId)
            {
                _problem = SalesPanelHelpers.Missing("lines.itemId", UiText.T("Choose an item on every line."));
                return;
            }

            var item = Items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.itemId", UiText.T("Choose an item on every line."));
                return;
            }

            if (!SalesPanelHelpers.TryPositive(line.Quantity, out _))
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", UiText.T("Enter a quantity greater than zero."));
                return;
            }

            var uom = string.IsNullOrWhiteSpace(line.Uom) ? item.BaseUom : line.Uom;
            var linePayload = new Dictionary<string, object?>
            {
                ["itemId"] = item.Id,
                ["quantity"] = new { value = line.Quantity, uom },
                ["uom"] = uom
            };
            var priceText = line.UnitPrice.Trim();

            if (priceText.Length > 0)
            {
                if (!SalesPanelHelpers.TryPositive(priceText, out _))
                {
                    _problem = SalesPanelHelpers.Missing("lines.unitPrice", UiText.T("Enter a price greater than zero or leave it blank to resolve automatically."));
                    return;
                }

                linePayload["unitPrice"] = new { amount = priceText, currency = Currency };
            }

            var discountText = line.DiscountPercent.Trim();

            if (discountText.Length > 0)
            {
                if (!SalesPanelHelpers.TryDiscount(discountText, out _))
                {
                    _problem = SalesPanelHelpers.Missing("lines.discountPercent", UiText.T("Enter a discount between 0 and 100 percent, or leave it blank."));
                    return;
                }

                linePayload["discountPercent"] = discountText;
                var reasonText = line.DiscountOverrideReason.Trim();

                if (reasonText.Length > 0)
                {
                    linePayload["discountOverrideReason"] = reasonText;
                }
            }

            lines.Add(linePayload);
        }

        _busy = true;
        var result = await Api.PostAsync<Quotation>("quotations", new
        {
            legalEntityId = entityId,
            customerId = _customerId,
            quotationDate,
            requestedDeliveryDate = deliveryDate,
            lines
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _lines = [new()];
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed class QuoteLineDraft
    {
        public Guid? ItemId { get; set; }
        public string Uom { get; set; } = "";
        public List<string> UomOptions { get; set; } = [];
        public string Quantity { get; set; } = "1";
        public string UnitPrice { get; set; } = "";
        public string DiscountPercent { get; set; } = "";
        public string DiscountOverrideReason { get; set; } = "";
        public int PreviewRequest { get; set; }
        public string PricePreview { get; set; } = "";
    }
}
