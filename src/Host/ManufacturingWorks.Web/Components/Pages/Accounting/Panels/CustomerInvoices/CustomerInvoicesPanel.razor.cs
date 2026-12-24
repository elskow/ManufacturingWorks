using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.CustomerInvoices;

public partial class CustomerInvoicesPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? PreselectDocument { get; set; }

    private List<CustomerInvoice> _customerInvoices = [];
    private List<CustomerCreditNote> _creditNotes = [];
    private List<BusinessPartner> _partners = [];
    private List<Item> _items = [];
    private CustomerInvoice? _selectedInvoice;
    private bool _busy;
    private bool _printBusy;
    private bool _exporting;
    private string _filter = "";
    private string? _statusFilter;
    private bool _preselectApplied;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadVersion;
    private bool _wasActive;

    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");
    private bool _canLedgerPost => Session.HasPermission("accounting.ledger.post");

    private IReadOnlyList<(string Status, int Count)> InvoiceStatusGroups =>
        _customerInvoices
            .GroupBy(invoice => invoice.Status, StringComparer.Ordinal)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .OrderBy(item => Display.StatusRank(item.Status))
            .ThenBy(item => Display.Label(item.Status), StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<CustomerInvoice> FilteredInvoices
    {
        get
        {
            var token = _filter.Trim();

            return _customerInvoices
                .Where(invoice => _statusFilter is null || invoice.Status == _statusFilter)
                .Where(invoice => token.Length == 0
                    || invoice.DocumentNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || PartnerLabel(invoice.CustomerId).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || invoice.DeliveryNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || Display.Label(invoice.Status).Contains(token, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    private int OpenReceivableCount =>
        _customerInvoices.Count(invoice => invoice.OutstandingAmount.AmountValue > 0);

    private decimal ReceivableTotal =>
        _customerInvoices.Where(invoice => invoice.OutstandingAmount.AmountValue > 0).Sum(invoice => invoice.OutstandingAmount.AmountValue);

    private bool HasPastDueReceivables =>
        _customerInvoices.Any(invoice => invoice.OutstandingAmount.AmountValue > 0 && IsOverdue(invoice));

    private IReadOnlyList<AgingBucket> ReceivableAging
    {
        get
        {
            var amounts = new decimal[5];
            var counts = new int[5];
            var today = DateOnly.FromDateTime(DateTime.UtcNow);

            foreach (var invoice in _customerInvoices.Where(invoice => invoice.OutstandingAmount.AmountValue > 0))
            {
                var days = today.DayNumber - invoice.DueDate.DayNumber;
                var index = days <= 0 ? 0 : days <= 30 ? 1 : days <= 60 ? 2 : days <= 90 ? 3 : 4;
                amounts[index] += invoice.OutstandingAmount.AmountValue;
                counts[index]++;
            }

            string[] labels = [UiText.T("Current"), UiText.T("1–30 days"), UiText.T("31–60 days"), UiText.T("61–90 days"), UiText.T("90+ days")];
            return labels.Select((label, index) => new AgingBucket(label, counts[index], amounts[index])).ToList();
        }
    }

    private IReadOnlyList<CustomerCreditNote> CorrectingCreditNotes =>
        _selectedInvoice is { } invoice
            ? _creditNotes.Where(note => note.CorrectsInvoiceId == invoice.Id).OrderByDescending(note => note.CreditDate).ToList()
            : [];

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
            _customerInvoices = [];
            _creditNotes = [];
            _selectedInvoice = null;
            _preselectApplied = false;
            _filter = "";
            _statusFilter = null;
        }

        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _pageProblem = null;

        var invoices = await Api.GetAllAsync<CustomerInvoice>($"customer-invoices?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!invoices.Ok || invoices.Value is null)
        {
            _pageProblem = invoices.Problem;
            return;
        }

        _customerInvoices = invoices.Value
            .OrderByDescending(x => x.InvoiceDate)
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

        if (_items.Count == 0)
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (version != _loadVersion)
            {
                return;
            }

            if (items.Ok && items.Value is not null)
            {
                _items = items.Value;
            }
        }

        var creditNotes = await Api.GetAllAsync<CustomerCreditNote>($"customer-credit-notes?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (creditNotes.Ok && creditNotes.Value is not null)
        {
            _creditNotes = creditNotes.Value;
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
        _selectedInvoice = _customerInvoices.FirstOrDefault(invoice => invoice.Id == preselect);
    }

    private string PartnerLabel(Guid partnerId) => AccountingInputs.PartnerLabel(_partners, partnerId);

    private string ItemLabel(Guid itemId) =>
        _items.FirstOrDefault(item => item.Id == itemId) is { } item ? $"{item.Code} · {item.Name}" : AccountingInputs.ShortId(itemId);

    private bool IsOverdue(CustomerInvoice invoice) =>
        invoice.OutstandingAmount.AmountValue > 0
        && invoice.DueDate < DateOnly.FromDateTime(DateTime.UtcNow);

    private string DueIndicator(CustomerInvoice invoice)
    {
        if (invoice.OutstandingAmount.AmountValue <= 0)
        {
            return UiText.T("Settled");
        }

        var days = DateOnly.FromDateTime(DateTime.UtcNow).DayNumber - invoice.DueDate.DayNumber;
        return days > 0
            ? UiText.T(days == 1 ? "{0} day overdue" : "{0} days overdue", days)
            : days == 0
                ? UiText.T("Due today")
                : UiText.T(-days == 1 ? "Due in {0} day" : "Due in {0} days", -days);
    }

    private bool CanSettleCustomerInvoice(CustomerInvoice invoice) =>
        _canSubledgerManage
        && _canLedgerPost
        && invoice.Status is "posted" or "partially_paid"
        && invoice.OutstandingAmount.AmountValue > 0;

    private void OpenInvoice(CustomerInvoice invoice) => _selectedInvoice = invoice;

    private void CloseInvoice() => _selectedInvoice = null;

    private async Task StatusFilterChanged(string? status)
    {
        _statusFilter = status;
        await Task.CompletedTask;
    }

    private async Task ExportAsync()
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        try
        {
            var headers = new[] { UiText.T("Invoice"), UiText.T("Customer"), UiText.T("Invoice date"), UiText.T("Due date"), UiText.T("Delivery"), UiText.T("Payment terms"), UiText.T("Status"), UiText.T("Net"), UiText.T("Tax"), UiText.T("Gross"), UiText.T("Outstanding") };
            var rows = FilteredInvoices
                .Select(invoice => (IReadOnlyList<string>)new[]
                {
                    invoice.DocumentNumber,
                    PartnerLabel(invoice.CustomerId),
                    invoice.InvoiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    invoice.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    invoice.DeliveryNumber,
                    invoice.PaymentTerms ?? "",
                    Display.Label(invoice.Status),
                    Display.Money(invoice.NetAmount),
                    Display.Money(invoice.TaxAmount),
                    Display.Money(invoice.GrossAmount),
                    Display.Money(invoice.OutstandingAmount),
                })
                .ToList();
            await CsvExport.DownloadAsync(JS, "customer-invoices", headers, rows);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task PrintInvoiceAsync(CustomerInvoice invoice)
    {
        if (_printBusy)
        {
            return;
        }

        _printBusy = true;
        _actionProblem = null;
        _success = null;

        try
        {
            _actionProblem = await DocumentPrinter.PrintAsync(Api, JS, $"customer-invoices/{invoice.Id}/document");

            if (_actionProblem is null)
            {
                _success = UiText.T("Opened printable document for {0}.", invoice.DocumentNumber);
            }
        }
        finally
        {
            _printBusy = false;
        }
    }

    private async Task IssueTaxInvoiceAsync(CustomerInvoice invoice)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<TaxInvoice>(
            $"customer-invoices/{invoice.Id}/tax-invoice",
            new { transactionCode = "01" },
            idempotencyKey: AccountingInputs.NewKey("tax_invoice"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Tax invoice {0} issued.", result.Value.DocumentNumber);
    }

    private async Task RecordCustomerReceiptAsync(CustomerInvoice invoice)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Chains.SettleCustomerInvoiceAsync(invoice, CancellationToken.None);

        _busy = false;

        _selectedInvoice = null;
        await LoadAsync(invoice.LegalEntityId);

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Summary;
    }

    private sealed record AgingBucket(string Label, int Count, decimal Amount);
}
