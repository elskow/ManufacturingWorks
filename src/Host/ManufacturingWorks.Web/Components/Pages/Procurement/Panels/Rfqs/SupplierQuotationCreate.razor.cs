using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Rfqs;

public partial class SupplierQuotationCreate
{
    [Parameter, EditorRequired] public IReadOnlyList<Rfq> Rfqs { get; set; } = [];

    [Parameter, EditorRequired] public IEnumerable<BusinessPartner> Suppliers { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public string Currency { get; set; } = "";

    [Parameter] public EventCallback OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private ApiProblem? _actionProblem;
    private bool _busy;
    private Guid? _quoteRfqId;
    private Guid? _quoteLineId;
    private Guid? _quoteSupplierId;
    private string _quotePrice = "";
    private string _quoteCurrency = "";
    private string _quoteUom = "";
    private string _quoteDeliveryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(14)).ToString("yyyy-MM-dd");
    private string _quoteTerms = "";

    private Rfq? QuoteRfq =>
        Rfqs.FirstOrDefault(x => x.Id == _quoteRfqId);

    private void QuoteRfqChanged()
    {
        _quoteLineId = null;
        _quoteSupplierId = null;
        _quoteUom = "";
        _quoteCurrency = Currency;
    }

    private void QuoteLineChanged()
    {
        if (QuoteRfq is { } rfq
            && rfq.Lines.FirstOrDefault(x => x.Id == _quoteLineId) is { } line)
        {
            _quoteUom = line.Quantity.Uom;
        }
    }

    private async Task RecordQuotationAsync()
    {
        _actionProblem = null;

        if (QuoteRfq is not { } rfq)
        {
            _actionProblem = Missing("rfqId", UiText.T("Choose an issued RFQ."));
            return;
        }

        if (_quoteLineId is not { } lineId
            || rfq.Lines.FirstOrDefault(x => x.Id == lineId) is not { } line)
        {
            _actionProblem = Missing("rfqLineId", UiText.T("Choose an RFQ line."));
            return;
        }

        if (_quoteSupplierId is not { } supplierId || !rfq.InvitedSupplierIds.Contains(supplierId))
        {
            _actionProblem = Missing("supplierId", UiText.T("Choose a supplier invited to this RFQ."));
            return;
        }

        if (!decimal.TryParse(_quotePrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var unitPrice)
            || unitPrice <= 0)
        {
            _actionProblem = Missing("unitPrice", UiText.T("Enter a unit price greater than zero."));
            return;
        }

        if (!DateOnly.TryParse(_quoteDeliveryDate, CultureInfo.InvariantCulture, out var deliveryDate))
        {
            _actionProblem = Missing("deliveryDate", UiText.T("Enter the delivery date as yyyy-MM-dd."));
            return;
        }

        var currency = _quoteCurrency.Trim().ToUpperInvariant();

        if (currency.Length != 3)
        {
            _actionProblem = Missing("currency", UiText.T("Enter the three-letter quotation currency code."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<Rfq>($"rfqs/{rfq.Id}/quotations", new
        {
            supplierId,
            rfqLineId = line.Id,
            unitPrice = new
            {
                amount = unitPrice.ToString("0.0000", CultureInfo.InvariantCulture),
                currency,
            },
            uom = _quoteUom.Trim(),
            deliveryDate,
            paymentTermsCode = NullIfEmpty(_quoteTerms),
        });

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        await OnCreated.InvokeAsync();
        _quotePrice = "";
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
