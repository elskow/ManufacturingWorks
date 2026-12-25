using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.CustomerReceipts;

public partial class CustomerReceiptCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<CustomerInvoice> CustomerInvoices { get; set; } = [];

    [Parameter] public IReadOnlyList<Account> Accounts { get; set; } = [];

    [Parameter] public EventCallback<CustomerReceipt> OnCreated { get; set; }

    private Guid? _receiptCustomerId;
    private Guid? _receiptInvoiceId;
    private string _receiptAmount = "";
    private string _receiptValueDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _receiptBankAccount = "";
    private string? _receiptKey;

    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;

    private IEnumerable<BusinessPartner> Customers =>
        Partners.Where(x => x.IsActive && x.IsCustomer).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Account> BankAccounts =>
        Accounts.Where(x => x.Active && string.Equals(x.ControlRole, "bank", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<CustomerInvoice> OpenCustomerInvoices =>
        CustomerInvoices
            .Where(x => x.CustomerId == _receiptCustomerId
                && x.Status is "posted" or "partially_paid"
                && x.OutstandingAmount.AmountValue > 0
                && x.Currency == Currency)
            .OrderBy(x => x.InvoiceDate)
            .ThenBy(x => x.DocumentNumber, StringComparer.Ordinal);

    private CustomerInvoice? SelectedInvoice =>
        _receiptInvoiceId is { } invoiceId
            ? CustomerInvoices.FirstOrDefault(x => x.Id == invoiceId)
            : null;

    private decimal EnteredAmount =>
        AccountingInputs.TryPositiveMoney(_receiptAmount, Currency, out var amount) ? amount : 0m;

    protected override void OnParametersSet()
    {
        if (EntityId is { } entityId && _loadedEntityId != entityId)
        {
            _loadedEntityId = entityId;
            _problem = null;
            _receiptCustomerId = null;
            _receiptInvoiceId = null;
            _receiptAmount = "";
            _receiptBankAccount = "";
            _receiptKey = null;
        }

        var accounts = BankAccounts.Select(x => x.Code).ToList();

        if (_receiptBankAccount.Length == 0 || !accounts.Contains(_receiptBankAccount, StringComparer.Ordinal))
        {
            _receiptBankAccount = accounts.FirstOrDefault() ?? "";
        }
    }

    private string CustomerLabel(Guid customerId)
    {
        var customer = Partners.FirstOrDefault(x => x.Id == customerId);
        return customer is null ? AccountingInputs.ShortId(customerId) : $"{customer.Code} · {customer.Name}";
    }

    private void ReceiptCustomerChanged()
    {
        _receiptInvoiceId = null;
        _receiptAmount = "";
    }

    private void ReceiptInvoiceChanged() =>
        _receiptAmount = SelectedInvoice is { } invoice
            ? Display.AmountInput(invoice.OutstandingAmount.AmountValue, Currency)
            : "";

    private async Task CreateCustomerReceiptAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_receiptCustomerId is not { } customerId)
        {
            _problem = AccountingInputs.Missing("customerId", UiText.T("Choose a customer."));
            return;
        }

        if (_receiptInvoiceId is not { } invoiceId)
        {
            _problem = AccountingInputs.Missing("customerInvoiceId", UiText.T("Choose an open invoice."));
            return;
        }

        if (CustomerInvoices.FirstOrDefault(x => x.Id == invoiceId) is not { } invoice)
        {
            _problem = AccountingInputs.Missing("customerInvoiceId", UiText.T("Choose an open invoice of the selected customer."));
            return;
        }

        if (!AccountingInputs.TryPositiveMoney(_receiptAmount, Currency, out var amount))
        {
            _problem = AccountingInputs.Missing("amount", UiText.T("Enter a receipt amount greater than zero."));
            return;
        }

        if (amount > invoice.OutstandingAmount.AmountValue)
        {
            _problem = AccountingInputs.Missing("allocations.amount", UiText.T("The allocation exceeds the invoice outstanding amount."));
            return;
        }

        if (!DateOnly.TryParse(_receiptValueDate, CultureInfo.InvariantCulture, out var valueDate))
        {
            _problem = AccountingInputs.Missing("valueDate", UiText.T("Enter the value date as yyyy-MM-dd."));
            return;
        }

        var bankAccountCode = _receiptBankAccount.Trim();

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

        var formatted = amount.ToString("0.0000", CultureInfo.InvariantCulture);

        _busy = true;
        _receiptKey ??= AccountingInputs.NewKey("customer_receipt");

        var result = await Api.PostAsync<CustomerReceipt>(
            "customer-receipts",
            new
            {
                customerId,
                legalEntityId = entityId,
                bankAccountCode,
                valueDate,
                currency,
                amount = new { amount = formatted, currency },
                allocations = new[]
                {
                    new
                    {
                        customerInvoiceId = invoiceId,
                        amount = new { amount = formatted, currency }
                    }
                }
            },
            idempotencyKey: _receiptKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _receiptKey = null;
        _receiptInvoiceId = null;
        _receiptAmount = "";
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "create-customer-receipt");
        await OnCreated.InvokeAsync(result.Value);
    }
}
