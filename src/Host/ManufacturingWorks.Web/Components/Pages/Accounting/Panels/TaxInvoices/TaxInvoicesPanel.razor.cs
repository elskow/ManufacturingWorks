using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;
using System.Text;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.TaxInvoices;

public partial class TaxInvoicesPanel
{
    [Parameter] public Guid? EntityId { get; set; }
    [Parameter] public string Currency { get; set; } = "";
    [Parameter] public bool Active { get; set; }

    private List<TaxInvoice> _invoices = [];
    private TaxInvoice? _selected;
    private bool _loading;
    private bool _busy;
    private bool _printBusy;
    private string _filter = "";
    private string? _statusFilter;
    private string? _action;
    private string _reason = "";
    private string _transactionCode = "";
    private string _issueDate = "";
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private Guid? _loadedEntityId;
    private int _loadVersion;
    private bool _wasActive;

    private bool _canManage => Session.HasPermission("accounting.subledger.manage");

    private IReadOnlyList<TaxInvoice> FilteredInvoices
    {
        get
        {
            var token = _filter.Trim();

            return _invoices
                .Where(invoice => string.IsNullOrEmpty(_statusFilter) || invoice.Status == _statusFilter)
                .Where(invoice => token.Length == 0
                    || invoice.DocumentNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || invoice.CustomerInvoiceNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || (invoice.BuyerName ?? "").Contains(token, StringComparison.OrdinalIgnoreCase))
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
            _invoices = [];
            _selected = null;
            _filter = "";
            _statusFilter = null;
            _action = null;
            _actionProblem = null;
            _success = null;
        }

        await LoadAsync(entityId);
    }

    private async Task ReloadAsync()
    {
        if (EntityId is { } entityId)
        {
            await LoadAsync(entityId);
        }
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        var selectedId = _selected?.Id;
        _loading = true;
        _pageProblem = null;

        var result = await Api.GetAllAsync<TaxInvoice>($"tax-invoices?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        _loading = false;

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _invoices = result.Value
            .OrderByDescending(x => x.IssuedAt)
            .ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal)
            .ToList();
        _selected = selectedId is { } id
            ? _invoices.FirstOrDefault(x => x.Id == id)
            : null;
    }

    private void OpenInvoice(TaxInvoice invoice)
    {
        _selected = invoice;
        _action = null;
        _actionProblem = null;
        _success = null;
    }

    private void CloseInvoice()
    {
        _selected = null;
        _action = null;
        _actionProblem = null;
    }

    private void BeginAction(string action)
    {
        _action = action;
        _reason = "";
        _transactionCode = "";
        _issueDate = "";
        _actionProblem = null;
        _success = null;
    }

    private void CancelAction()
    {
        _action = null;
        _actionProblem = null;
    }

    private async Task SelectByIdAsync(Guid invoiceId)
    {
        if (_invoices.FirstOrDefault(x => x.Id == invoiceId) is { } invoice)
        {
            OpenInvoice(invoice);
            return;
        }

        if (EntityId is not { } entityId)
        {
            return;
        }

        _actionProblem = null;
        var result = await Api.GetAsync<TaxInvoice>($"tax-invoices/{invoiceId}");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        if (_invoices.All(x => x.Id != result.Value.Id))
        {
            _invoices.Add(result.Value);
        }

        _selected = result.Value;
        _action = null;
        await LoadAsync(entityId);
    }

    private async Task SubmitActionAsync()
    {
        if (_selected is not { } invoice || _action is null)
        {
            return;
        }

        var reason = _reason.Trim();

        if (reason.Length is 0 or > 512)
        {
            _actionProblem = AccountingInputs.Missing("reason", UiText.T("Enter a reason of at most 512 characters."));
            return;
        }

        if (_action == "replace" && !string.IsNullOrWhiteSpace(_issueDate)
            && !DateOnly.TryParseExact(_issueDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            _actionProblem = AccountingInputs.Missing("issueDate", UiText.T("Enter a valid date."));
            return;
        }

        _actionProblem = null;
        _success = null;
        _busy = true;
        var action = _action;

        ApiResponse<TaxInvoice> result;

        if (action == "cancel")
        {
            result = await Api.PostAsync<TaxInvoice>(
                $"tax-invoices/{invoice.Id}/cancel",
                new { reason },
                ifMatch: invoice.Version);
        }
        else
        {
            DateOnly? issueDate = string.IsNullOrWhiteSpace(_issueDate)
                ? null
                : DateOnly.ParseExact(_issueDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            result = await Api.PostAsync<TaxInvoice>(
                $"tax-invoices/{invoice.Id}/replace",
                new
                {
                    reason,
                    transactionCode = AccountingInputs.NullIfEmpty(_transactionCode),
                    issueDate,
                },
                idempotencyKey: AccountingInputs.NewKey("tax_invoice_replace"),
                ifMatch: invoice.Version);
        }

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var saved = result.Value;
        _action = null;
        _reason = "";
        _transactionCode = "";
        _issueDate = "";
        _success = action == "cancel"
            ? UiText.T("Tax invoice {0} cancelled.", saved.DocumentNumber)
            : UiText.T("Tax invoice {0} issued as a replacement.", saved.DocumentNumber);

        if (EntityId is { } entityId)
        {
            await LoadAsync(entityId);
            _selected = _invoices.FirstOrDefault(x => x.Id == saved.Id) ?? saved;
        }
        else
        {
            _selected = saved;
        }
    }

    private async Task DownloadAsync(TaxInvoice invoice, string format)
    {
        _actionProblem = null;
        _busy = true;

        var result = await Api.GetBytesAsync($"tax-invoices/{invoice.Id}/export?format={format}");
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var mime = format == "csv" ? "text/csv;charset=utf-8" : "application/json;charset=utf-8";
        await JS.InvokeVoidAsync(
            "mwShell.downloadText",
            $"tax-invoice-{invoice.DocumentNumber}.{format}",
            Encoding.UTF8.GetString(result.Value),
            mime);
    }

    private async Task DownloadEfakturAsync(TaxInvoice invoice, string format)
    {
        _actionProblem = null;
        _busy = true;

        var result = await Api.GetBytesAsync($"tax-invoices/{invoice.Id}/efaktur?format={format}");
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var mime = format == "csv" ? "text/csv;charset=utf-8" : "application/json;charset=utf-8";
        await JS.InvokeVoidAsync(
            "mwShell.downloadText",
            $"efaktur-{invoice.DocumentNumber}.{format}",
            Encoding.UTF8.GetString(result.Value),
            mime);
    }

    private async Task PrintInvoiceAsync(TaxInvoice invoice)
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
            _actionProblem = await DocumentPrinter.PrintAsync(Api, JS, $"tax-invoices/{invoice.Id}/document");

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
}
