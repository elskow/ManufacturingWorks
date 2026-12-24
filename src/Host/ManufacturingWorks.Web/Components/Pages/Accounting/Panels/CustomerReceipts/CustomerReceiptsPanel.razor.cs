using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.CustomerReceipts;

public partial class CustomerReceiptsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? PreselectDocument { get; set; }

    private List<CustomerReceipt> _customerReceipts = [];
    private List<CustomerInvoice> _customerInvoices = [];
    private List<BusinessPartner> _partners = [];
    private List<Account> _accounts = [];
    private CustomerReceipt? _selectedReceipt;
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

    private IReadOnlyList<(string Status, int Count)> ReceiptStatusGroups =>
        _customerReceipts
            .GroupBy(receipt => receipt.Status, StringComparer.Ordinal)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .OrderBy(item => Display.StatusRank(item.Status))
            .ThenBy(item => Display.Label(item.Status), StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<CustomerReceipt> FilteredReceipts
    {
        get
        {
            var token = _filter.Trim();

            return _customerReceipts
                .Where(receipt => _statusFilter is null || receipt.Status == _statusFilter)
                .Where(receipt => token.Length == 0
                    || receipt.DocumentNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || receipt.BankAccountCode.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || PartnerLabel(receipt.CustomerId).Contains(token, StringComparison.OrdinalIgnoreCase))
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
            _customerReceipts = [];
            _customerInvoices = [];
            _selectedReceipt = null;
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

        var receipts = await Api.GetAllAsync<CustomerReceipt>($"customer-receipts?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!receipts.Ok || receipts.Value is null)
        {
            _pageProblem = receipts.Problem;
            return;
        }

        _customerReceipts = receipts.Value
            .OrderByDescending(x => x.ValueDate)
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

        var invoices = await Api.GetAllAsync<CustomerInvoice>($"customer-invoices?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!invoices.Ok || invoices.Value is null)
        {
            _actionProblem = invoices.Problem;
            return;
        }

        _customerInvoices = invoices.Value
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
        _selectedReceipt = _customerReceipts.FirstOrDefault(receipt => receipt.Id == preselect);
    }

    private async Task ExportReceiptsAsync()
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        try
        {
            var headers = new[] { UiText.T("Number"), UiText.T("Customer"), UiText.T("Value date"), UiText.T("Bank account"), UiText.T("Currency"), UiText.T("Status"), UiText.T("Received"), UiText.T("Unapplied") };
            var rows = FilteredReceipts
                .Select(receipt => (IReadOnlyList<string>)new[]
                {
                    receipt.DocumentNumber,
                    PartnerLabel(receipt.CustomerId),
                    receipt.ValueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    AccountingInputs.AccountLabel(_accounts, receipt.BankAccountCode),
                    receipt.Currency,
                    Display.Label(receipt.Status),
                    Display.Money(receipt.ReceivedAmount),
                    Display.Money(receipt.UnappliedAmount),
                })
                .ToList();
            await CsvExport.DownloadAsync(JS, "customer-receipts", headers, rows);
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
        _customerInvoices.FirstOrDefault(invoice => invoice.Id == invoiceId)?.DocumentNumber ?? AccountingInputs.ShortId(invoiceId);

    private string InvoiceOutstanding(Guid invoiceId) =>
        _customerInvoices.FirstOrDefault(invoice => invoice.Id == invoiceId) is { } invoice
            ? Display.Money(invoice.OutstandingAmount)
            : "—";

    private void OpenReceipt(CustomerReceipt receipt) => _selectedReceipt = receipt;

    private void CloseReceipt() => _selectedReceipt = null;

    private async Task PostCustomerReceiptAsync(CustomerReceipt receipt)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<CustomerReceipt>(
            $"customer-receipts/{receipt.Id}/post",
            idempotencyKey: AccountingInputs.NewKey("customer_receipt_post"),
            ifMatch: receipt.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Customer receipt {0} posted.", result.Value.DocumentNumber);
        await LoadAsync(receipt.LegalEntityId);
    }

    private async Task CustomerReceiptCreatedAsync(CustomerReceipt receipt)
    {
        _success = UiText.T("Customer receipt {0} recorded as a draft.", receipt.DocumentNumber);
        await LoadAsync(receipt.LegalEntityId);
        _selectedReceipt = _customerReceipts.FirstOrDefault(x => x.Id == receipt.Id);
    }
}
