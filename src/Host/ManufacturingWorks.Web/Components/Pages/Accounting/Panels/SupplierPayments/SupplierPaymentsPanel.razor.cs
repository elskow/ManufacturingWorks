using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.SupplierPayments;

public partial class SupplierPaymentsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? PreselectDocument { get; set; }

    private List<SupplierPayment> _supplierPayments = [];
    private List<SupplierInvoice> _supplierInvoices = [];
    private List<BusinessPartner> _partners = [];
    private List<Account> _accounts = [];
    private List<TaxCode> _withholdingTaxCodes = [];
    private SupplierPayment? _selectedPayment;
    private string _filter = "";
    private string? _statusFilter;
    private bool _busy;
    private bool _exporting;
    private bool _preselectApplied;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadVersion;
    private bool _wasActive;

    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");
    private bool _canLedgerPost => Session.HasPermission("accounting.ledger.post");

    private IReadOnlyList<(string Status, int Count)> PaymentStatusGroups =>
        _supplierPayments
            .GroupBy(payment => payment.Status, StringComparer.Ordinal)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .OrderBy(item => Display.StatusRank(item.Status))
            .ThenBy(item => Display.Label(item.Status), StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<SupplierPayment> FilteredPayments
    {
        get
        {
            var token = _filter.Trim();

            return _supplierPayments
                .Where(payment => _statusFilter is null || payment.Status == _statusFilter)
                .Where(payment => token.Length == 0
                    || payment.DocumentNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || payment.BankAccountCode.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || (payment.WithholdingTaxCode?.Contains(token, StringComparison.OrdinalIgnoreCase) ?? false)
                    || PartnerLabel(payment.SupplierId).Contains(token, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        var entityChanged = _loadedEntityId != entityId;

        if (!entityChanged && !(Active && !_wasActive))
        {
            _wasActive = Active;
            return;
        }

        _wasActive = Active;

        if (entityChanged)
        {
            _loadedEntityId = entityId;
            _actionProblem = null;
            _success = null;
            _supplierPayments = [];
            _supplierInvoices = [];
            _withholdingTaxCodes = [];
            _selectedPayment = null;
            _statusFilter = null;
            _filter = "";
            _preselectApplied = false;
        }

        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _pageProblem = null;

        var payments = await Api.GetAllAsync<SupplierPayment>($"supplier-payments?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!payments.Ok || payments.Value is null)
        {
            _pageProblem = payments.Problem;
            return;
        }

        _supplierPayments = payments.Value
            .OrderByDescending(x => x.PaymentDate)
            .ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        if (_partners.Count == 0)
        {
            var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");

            if (version != _loadVersion)
            {
                return;
            }

            if (!partners.Ok || partners.Value is null)
            {
                _actionProblem = partners.Problem;
                return;
            }

            _partners = partners.Value;
        }

        var invoices = await Api.GetAllAsync<SupplierInvoice>($"supplier-invoices?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!invoices.Ok || invoices.Value is null)
        {
            _actionProblem = invoices.Problem;
            return;
        }

        _supplierInvoices = invoices.Value
            .OrderByDescending(x => x.InvoiceDate)
            .ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal)
            .ToList();

        if (_canSubledgerManage)
        {
            var accounts = await Api.GetAllAsync<Account>($"accounts?legalEntityId={entityId}");

            if (version != _loadVersion)
            {
                return;
            }

            if (!accounts.Ok || accounts.Value is null)
            {
                _actionProblem = accounts.Problem;
                return;
            }

            _accounts = accounts.Value;

            var taxCodes = await Api.GetAllAsync<TaxCode>($"tax-codes?legalEntityId={entityId}&kind=withholding");

            if (version != _loadVersion)
            {
                return;
            }

            if (!taxCodes.Ok || taxCodes.Value is null)
            {
                _actionProblem = taxCodes.Problem;
                _withholdingTaxCodes = [];
            }
            else
            {
                _withholdingTaxCodes = taxCodes.Value;
            }
        }

        ApplyPreselect();
    }

    private void ApplyPreselect()
    {
        if (_preselectApplied || PreselectDocument is not { } preselect)
        {
            return;
        }

        _preselectApplied = true;
        _selectedPayment = _supplierPayments.FirstOrDefault(payment => payment.Id == preselect);
    }

    private async Task ExportPaymentsAsync()
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        try
        {
            var headers = new[] { UiText.T("Number"), UiText.T("Supplier"), UiText.T("Payment date"), UiText.T("Bank account"), UiText.T("Currency"), UiText.T("Status"), UiText.T("Paid amount"), UiText.T("Withholding tax code"), UiText.T("Withholding tax"), UiText.T("Net cash") };
            var rows = FilteredPayments
                .Select(payment => (IReadOnlyList<string>)new[]
                {
                    payment.DocumentNumber,
                    PartnerLabel(payment.SupplierId),
                    payment.PaymentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    AccountingInputs.AccountLabel(_accounts, payment.BankAccountCode),
                    payment.Currency,
                    Display.Label(payment.Status),
                    Display.Money(payment.PaidAmount),
                    payment.WithholdingTaxCode ?? "",
                    payment.WithholdingTaxAmount is { } withholdingAmount ? Display.Money(withholdingAmount) : "",
                    Display.Money(payment.NetCashAmount),
                })
                .ToList();
            await CsvExport.DownloadAsync(JS, "supplier-payments", headers, rows);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task StatusFilterChanged(string? status)
    {
        _statusFilter = status;
        await Task.CompletedTask;
    }

    private string PartnerLabel(Guid partnerId) => AccountingInputs.PartnerLabel(_partners, partnerId);

    private string InvoiceNumber(Guid invoiceId) =>
        _supplierInvoices.FirstOrDefault(invoice => invoice.Id == invoiceId)?.DocumentNumber ?? AccountingInputs.ShortId(invoiceId);

    private string InvoiceOutstanding(Guid invoiceId) =>
        _supplierInvoices.FirstOrDefault(invoice => invoice.Id == invoiceId) is { } invoice
            ? Display.Money(invoice.OutstandingAmount)
            : "—";

    private string WithholdingAccountLabel(Guid? accountId)
    {
        if (accountId is not { } id)
        {
            return "—";
        }

        var account = _accounts.FirstOrDefault(x => x.Id == id);
        return account is null ? AccountingInputs.ShortId(id) : $"{account.Code} · {account.Name}";
    }

    private static string PostPrompt(SupplierPayment payment) =>
        payment.WithholdingTaxAmount is { } withholdingAmount
            ? UiText.T("Post supplier payment {0} · {1} gross, {2} withholding, {3} net cash? This posts the payment and applies its invoice allocations.", payment.DocumentNumber, Display.Money(payment.PaidAmount), Display.Money(withholdingAmount), Display.Money(payment.NetCashAmount))
            : UiText.T("Post supplier payment {0} · {1}? This posts the payment and applies its invoice allocations.", payment.DocumentNumber, Display.Money(payment.PaidAmount));

    private void OpenPayment(SupplierPayment payment) => _selectedPayment = payment;

    private void ClosePayment() => _selectedPayment = null;

    private async Task PostSupplierPaymentAsync(SupplierPayment payment)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<SupplierPayment>(
            $"supplier-payments/{payment.Id}/post",
            idempotencyKey: AccountingInputs.NewKey("supplier_payment_post"),
            ifMatch: payment.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Supplier payment {0} posted.", result.Value.DocumentNumber);
        await LoadAsync(payment.LegalEntityId);
    }

    private async Task SupplierPaymentCreatedAsync(SupplierPayment payment)
    {
        _success = UiText.T("Supplier payment {0} recorded as a draft.", payment.DocumentNumber);
        await LoadAsync(payment.LegalEntityId);
        _selectedPayment = _supplierPayments.FirstOrDefault(x => x.Id == payment.Id);
    }
}
