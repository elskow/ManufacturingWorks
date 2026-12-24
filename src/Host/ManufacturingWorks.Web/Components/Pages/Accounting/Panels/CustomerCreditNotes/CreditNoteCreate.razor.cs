using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Pages.Accounting.Panels;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.CustomerCreditNotes;

public partial class CreditNoteCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<CustomerInvoice> CustomerInvoices { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<TaxCode> TaxCodes { get; set; } = [];

    [Parameter] public EventCallback<CustomerCreditNote> OnCreated { get; set; }

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private Guid? _creditCustomerId;
    private Guid? _creditInvoiceId;
    private Guid? _creditItemId;
    private string _creditDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _creditReason = "";
    private string _creditDescription = "";
    private string _creditQuantity = "1";
    private string _creditUom = "";
    private string _creditUnitPrice = "";
    private string _creditTaxCode = "VAT11";
    private bool _reviewing;
    private CreditNoteReview? _review;

    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;

    private IEnumerable<BusinessPartner> Customers =>
        Partners.Where(x => x.IsActive && x.IsCustomer).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Item> ActiveItems =>
        Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<TaxCode> OutputTaxCodes =>
        TaxCodes.Where(x => x.Active && x.Kind == "output").OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<CustomerInvoice> CorrectableInvoices =>
        CustomerInvoices
            .Where(x => x.Status is "posted" or "partially_paid"
                && x.OutstandingAmount.AmountValue > 0
                && (_creditCustomerId is null || x.CustomerId == _creditCustomerId)
                && x.Currency == Currency)
            .OrderBy(x => x.InvoiceDate)
            .ThenBy(x => x.DocumentNumber, StringComparer.Ordinal);

    private CustomerInvoice? SelectedInvoice =>
        _creditInvoiceId is { } invoiceId ? CustomerInvoices.FirstOrDefault(x => x.Id == invoiceId) : null;

    private TaxCode? SelectedTaxCode =>
        OutputTaxCodes.FirstOrDefault(x => string.Equals(x.Code, _creditTaxCode, StringComparison.OrdinalIgnoreCase));

    private decimal PreviewQuantity =>
        decimal.TryParse(_creditQuantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : 0m;

    private decimal PreviewUnitPrice =>
        decimal.TryParse(_creditUnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : 0m;

    private decimal PreviewGrossInput => decimal.Round(PreviewQuantity * PreviewUnitPrice, 4);

    private decimal PreviewNet => SelectedTaxCode?.IsInclusive == true
        ? decimal.Round(PreviewGrossInput / (1m + SelectedTaxCode.Rate), 4)
        : PreviewGrossInput;

    private decimal PreviewTax => SelectedTaxCode?.IsInclusive == true
        ? decimal.Round(PreviewGrossInput - PreviewNet, 4)
        : decimal.Round(PreviewNet * (SelectedTaxCode?.Rate ?? 0m), 4);

    private decimal PreviewGross => SelectedTaxCode?.IsInclusive == true
        ? PreviewGrossInput
        : PreviewNet + PreviewTax;

    protected override void OnParametersSet()
    {
        if (EntityId is { } entityId && _loadedEntityId != entityId)
        {
            _loadedEntityId = entityId;
            _problem = null;
            _creditInvoiceId = null;
            _reviewing = false;
            _review = null;
        }

        if (!TaxCodes.Any(x => x.Active && x.Kind == "output" && x.Code == _creditTaxCode))
        {
            _creditTaxCode = OutputTaxCodes.Select(x => x.Code).FirstOrDefault() ?? "VAT11";
        }
    }

    private void CreditCustomerChanged() => _creditInvoiceId = null;

    private void CreditItemChanged()
    {
        if (_creditItemId is { } itemId && Items.FirstOrDefault(x => x.Id == itemId) is { } item)
        {
            _creditUom = item.BaseUom;
        }
    }

    private void BackToEdit()
    {
        _reviewing = false;
        _review = null;
    }

    private Task ReviewCreditNoteAsync()
    {
        _problem = null;

        if (!TryBuildReview(out var review, out var problem))
        {
            _problem = problem;
            return Task.CompletedTask;
        }

        _review = review;
        _reviewing = true;
        return Task.CompletedTask;
    }

    private bool TryBuildReview(out CreditNoteReview? review, out ApiProblem? problem)
    {
        review = null;
        problem = null;

        if (EntityId is not { } entityId)
        {
            return false;
        }

        if (_creditCustomerId is not { } customerId)
        {
            problem = AccountingInputs.Missing("customerId", UiText.T("Choose a customer."));
            return false;
        }

        if (_creditInvoiceId is not { } invoiceId || SelectedInvoice is not { } invoice)
        {
            problem = AccountingInputs.Missing("correctsInvoiceId", UiText.T("Choose the invoice being corrected."));
            return false;
        }

        if (!DateOnly.TryParse(_creditDate, CultureInfo.InvariantCulture, out var creditDate))
        {
            problem = AccountingInputs.Missing("creditDate", UiText.T("Enter the credit date as yyyy-MM-dd."));
            return false;
        }

        var reason = _creditReason.Trim();

        if (reason.Length == 0)
        {
            problem = AccountingInputs.Missing("reason", UiText.T("Enter a reason."));
            return false;
        }

        var description = _creditDescription.Trim();

        if (description.Length == 0)
        {
            problem = AccountingInputs.Missing("lines.description", UiText.T("Enter a description."));
            return false;
        }

        if (!decimal.TryParse(_creditQuantity.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity) || quantity <= 0)
        {
            problem = AccountingInputs.Missing("lines.quantity", UiText.T("Enter a quantity greater than zero."));
            return false;
        }

        if (!decimal.TryParse(_creditUnitPrice.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var unitPrice) || unitPrice <= 0)
        {
            problem = AccountingInputs.Missing("lines.unitPrice", UiText.T("Enter a unit price greater than zero."));
            return false;
        }

        var taxCode = _creditTaxCode.Trim().ToUpperInvariant();

        if (taxCode.Length == 0)
        {
            problem = AccountingInputs.Missing("lines.taxCode", UiText.T("Choose a tax code."));
            return false;
        }

        var currency = Currency;

        if (currency.Length != 3)
        {
            problem = AccountingInputs.Missing("currency", UiText.T("The legal entity has no three-letter base currency."));
            return false;
        }

        var taxCodeEntry = OutputTaxCodes.FirstOrDefault(code => string.Equals(code.Code, taxCode, StringComparison.OrdinalIgnoreCase));
        var rate = taxCodeEntry?.Rate ?? 0m;
        var grossInput = decimal.Round(quantity * unitPrice, 4);
        var net = taxCodeEntry?.IsInclusive == true
            ? decimal.Round(grossInput / (1m + rate), 4)
            : grossInput;
        var tax = taxCodeEntry?.IsInclusive == true
            ? decimal.Round(grossInput - net, 4)
            : decimal.Round(net * rate, 4);
        var gross = taxCodeEntry?.IsInclusive == true ? grossInput : net + tax;
        var partner = Partners.FirstOrDefault(x => x.Id == customerId);
        var outstandingBefore = invoice.OutstandingAmount.AmountValue;
        var outstandingAfter = Math.Max(0m, outstandingBefore - gross);

        review = new CreditNoteReview(
            entityId,
            customerId,
            invoiceId,
            invoice.DocumentNumber,
            partner is null ? AccountingInputs.ShortId(customerId) : $"{partner.Code} · {partner.Name}",
            creditDate,
            reason,
            description,
            _creditItemId,
            quantity,
            _creditUom.Trim(),
            unitPrice,
            taxCode,
            net,
            tax,
            gross,
            outstandingBefore,
            outstandingAfter,
            currency);
        return true;
    }

    private async Task PostCreditNoteAsync()
    {
        _problem = null;

        if (_review is not { } review)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<CustomerCreditNote>(
            "customer-credit-notes",
            new
            {
                customerId = review.CustomerId,
                legalEntityId = review.LegalEntityId,
                correctsInvoiceId = review.InvoiceId,
                creditDate = review.CreditDate,
                currency = review.Currency,
                reason = review.Reason,
                lines = new[]
                {
                    new
                    {
                        itemId = review.ItemId,
                        quantity = review.Quantity,
                        uom = AccountingInputs.NullIfEmpty(review.Uom),
                        unitPrice = new
                        {
                            amount = review.UnitPrice.ToString("0.0000", CultureInfo.InvariantCulture),
                            currency = review.Currency,
                        },
                        taxCode = review.TaxCode,
                        description = review.Description,
                    },
                },
            },
            idempotencyKey: AccountingInputs.NewKey("customer_credit_note"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            _reviewing = false;
            _review = null;
            return;
        }

        _creditReason = "";
        _creditDescription = "";
        _creditQuantity = "1";
        _creditUom = "";
        _creditUnitPrice = "";
        _creditInvoiceId = null;
        _reviewing = false;
        _review = null;
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-credit-note");
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed record CreditNoteReview(
        Guid LegalEntityId,
        Guid CustomerId,
        Guid InvoiceId,
        string InvoiceNumber,
        string CustomerName,
        DateOnly CreditDate,
        string Reason,
        string Description,
        Guid? ItemId,
        decimal Quantity,
        string Uom,
        decimal UnitPrice,
        string TaxCode,
        decimal Net,
        decimal Tax,
        decimal Gross,
        decimal OutstandingBefore,
        decimal OutstandingAfter,
        string Currency);
}
