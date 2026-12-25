using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.SupplierPayments;

public partial class SupplierPaymentCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<SupplierInvoice> SupplierInvoices { get; set; } = [];

    [Parameter] public IReadOnlyList<Account> Accounts { get; set; } = [];

    [Parameter] public IReadOnlyList<TaxCode> WithholdingTaxCodes { get; set; } = [];

    [Parameter] public EventCallback<SupplierPayment> OnCreated { get; set; }

    private Guid? _supplierPaymentSupplierId;
    private Guid? _supplierPaymentInvoiceId;
    private string _supplierPaymentAmount = "";
    private string _supplierPaymentDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _supplierPaymentBankAccount = "";
    private string _withholdingTaxCode = "";
    private string? _supplierPaymentKey;

    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;

    private IEnumerable<BusinessPartner> Suppliers =>
        Partners.Where(x => x.IsActive && x.IsSupplier).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Account> BankAccounts =>
        Accounts.Where(x => x.Active && string.Equals(x.ControlRole, "bank", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<TaxCode> SelectableWithholdingTaxCodes =>
        WithholdingTaxCodes
            .Where(x => x.Active && x.Kind == "withholding")
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private TaxCode? SelectedWithholdingCode =>
        _withholdingTaxCode.Length == 0
            ? null
            : SelectableWithholdingTaxCodes.FirstOrDefault(x => x.Code == _withholdingTaxCode);

    private IEnumerable<SupplierInvoice> OpenSupplierInvoices =>
        SupplierInvoices
            .Where(x => x.SupplierId == _supplierPaymentSupplierId
                && x.Status is "posted" or "partially_paid"
                && x.OutstandingAmount.AmountValue > 0
                && x.Currency == Currency)
            .OrderBy(x => x.DueDate)
            .ThenBy(x => x.DocumentNumber, StringComparer.Ordinal);

    private SupplierInvoice? SelectedInvoice =>
        _supplierPaymentInvoiceId is { } invoiceId
            ? SupplierInvoices.FirstOrDefault(x => x.Id == invoiceId)
            : null;

    private decimal EnteredAmount =>
        AccountingInputs.TryPositiveMoney(_supplierPaymentAmount, Currency, out var amount) ? amount : 0m;

    protected override void OnParametersSet()
    {
        if (EntityId is { } entityId && _loadedEntityId != entityId)
        {
            _loadedEntityId = entityId;
            _problem = null;
            _supplierPaymentSupplierId = null;
            _supplierPaymentInvoiceId = null;
            _supplierPaymentAmount = "";
            _supplierPaymentBankAccount = "";
            _withholdingTaxCode = "";
            _supplierPaymentKey = null;
        }

        if (_withholdingTaxCode.Length > 0
            && SelectableWithholdingTaxCodes.All(x => x.Code != _withholdingTaxCode))
        {
            _withholdingTaxCode = "";
        }

        var accounts = BankAccounts.Select(x => x.Code).ToList();

        if (_supplierPaymentBankAccount.Length == 0 || !accounts.Contains(_supplierPaymentBankAccount, StringComparer.Ordinal))
        {
            _supplierPaymentBankAccount = accounts.FirstOrDefault() ?? "";
        }
    }

    private string SupplierLabel(Guid supplierId)
    {
        var supplier = Partners.FirstOrDefault(x => x.Id == supplierId);
        return supplier is null ? AccountingInputs.ShortId(supplierId) : $"{supplier.Code} · {supplier.Name}";
    }

    private static string FormatRate(decimal rate) =>
        (rate * 100m).ToString("0.####", CultureInfo.InvariantCulture) + "%";

    private static decimal PreviewWithholding(decimal baseAmount, TaxCode taxCode) =>
        Math.Round(baseAmount * taxCode.Rate, 4, MidpointRounding.AwayFromZero);

    private void SupplierPaymentSupplierChanged()
    {
        _supplierPaymentInvoiceId = null;
        _supplierPaymentAmount = "";
    }

    private void SupplierPaymentInvoiceChanged() =>
        _supplierPaymentAmount = SelectedInvoice is { } invoice
            ? Display.AmountInput(invoice.OutstandingAmount.AmountValue, Currency)
            : "";

    private async Task CreateSupplierPaymentAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_supplierPaymentSupplierId is not { } supplierId)
        {
            _problem = AccountingInputs.Missing("supplierId", UiText.T("Choose a supplier."));
            return;
        }

        if (_supplierPaymentInvoiceId is not { } invoiceId)
        {
            _problem = AccountingInputs.Missing("supplierInvoiceId", UiText.T("Choose an open invoice."));
            return;
        }

        if (SupplierInvoices.FirstOrDefault(x => x.Id == invoiceId) is not { } invoice)
        {
            _problem = AccountingInputs.Missing("supplierInvoiceId", UiText.T("Choose an open invoice of the selected supplier."));
            return;
        }

        if (!AccountingInputs.TryPositiveMoney(_supplierPaymentAmount, Currency, out var amount))
        {
            _problem = AccountingInputs.Missing("amount", UiText.T("Enter a payment amount greater than zero."));
            return;
        }

        if (amount > invoice.OutstandingAmount.AmountValue)
        {
            _problem = AccountingInputs.Missing("allocations.amount", UiText.T("The allocation exceeds the invoice outstanding amount."));
            return;
        }

        if (!DateOnly.TryParse(_supplierPaymentDate, CultureInfo.InvariantCulture, out var paymentDate))
        {
            _problem = AccountingInputs.Missing("paymentDate", UiText.T("Enter the payment date as yyyy-MM-dd."));
            return;
        }

        var bankAccountCode = _supplierPaymentBankAccount.Trim();

        if (bankAccountCode.Length == 0)
        {
            _problem = AccountingInputs.Missing("bankAccountCode", UiText.T("Choose a bank account."));
            return;
        }

        var currency = Currency;

        if (currency.Length != 3)
        {
            _problem = AccountingInputs.Missing("currency", UiText.T("The legal entity has no three-letter base currency."));
            return;
        }

        var withholdingTaxCode = _withholdingTaxCode.Trim();

        if (withholdingTaxCode.Length > 0
            && !SelectableWithholdingTaxCodes.Any(x => x.Code == withholdingTaxCode))
        {
            _problem = AccountingInputs.Missing("withholdingTaxCode", UiText.T("Choose an active withholding tax code."));
            return;
        }

        var formatted = amount.ToString("0.0000", CultureInfo.InvariantCulture);

        _busy = true;
        _supplierPaymentKey ??= AccountingInputs.NewKey("supplier_payment");

        var result = await Api.PostAsync<SupplierPayment>(
            "supplier-payments",
            new
            {
                supplierId,
                legalEntityId = entityId,
                bankAccountCode,
                paymentDate,
                currency,
                amount = new { amount = formatted, currency },
                allocations = new[]
                {
                    new
                    {
                        supplierInvoiceId = invoiceId,
                        amount = new { amount = formatted, currency }
                    }
                },
                withholdingTaxCode = withholdingTaxCode.Length == 0 ? null : withholdingTaxCode
            },
            idempotencyKey: _supplierPaymentKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            if (result.Status is 400 or 409 or 422)
            {
                _supplierPaymentKey = null;
            }
            return;
        }

        _supplierPaymentKey = null;
        _supplierPaymentInvoiceId = null;
        _supplierPaymentAmount = "";
        _withholdingTaxCode = "";
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "create-supplier-payment");
        await OnCreated.InvokeAsync(result.Value);
    }
}
