using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.CustomerCreditNotes;

public partial class CreditNotesPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? PreselectDocument { get; set; }

    private List<CustomerCreditNote> _creditNotes = [];
    private List<CustomerInvoice> _customerInvoices = [];
    private List<BusinessPartner> _partners = [];
    private List<Item> _items = [];
    private List<TaxCode> _taxCodes = [];
    private CustomerCreditNote? _selectedNote;
    private bool _preselectApplied;
    private bool _printBusy;
    private bool _exporting;
    private string _filter = "";
    private string? _statusFilter;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadVersion;
    private bool _wasActive;

    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");

    private IReadOnlyList<(string Status, int Count)> NoteStatusGroups =>
        _creditNotes
            .GroupBy(note => note.Status, StringComparer.Ordinal)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .OrderBy(item => Display.StatusRank(item.Status))
            .ThenBy(item => Display.Label(item.Status), StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<CustomerCreditNote> FilteredNotes
    {
        get
        {
            var token = _filter.Trim();

            return _creditNotes
                .Where(note => _statusFilter is null || note.Status == _statusFilter)
                .Where(note => token.Length == 0
                    || note.DocumentNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || PartnerLabel(note.CustomerId).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || InvoiceNumber(note.CorrectsInvoiceId).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || note.Reason.Contains(token, StringComparison.OrdinalIgnoreCase))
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
            _creditNotes = [];
            _customerInvoices = [];
            _selectedNote = null;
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

        var notes = await Api.GetAllAsync<CustomerCreditNote>($"customer-credit-notes?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!notes.Ok || notes.Value is null)
        {
            _pageProblem = notes.Problem;
            return;
        }

        _creditNotes = notes.Value
            .OrderByDescending(x => x.CreditDate)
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

        if (invoices.Ok && invoices.Value is not null)
        {
            _customerInvoices = invoices.Value
                .OrderByDescending(x => x.InvoiceDate)
                .ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal)
                .ToList();
        }

        if (_canSubledgerManage)
        {
            if (_items.Count == 0)
            {
                var items = await Api.GetAllAsync<Item>("items");

                if (version != _loadVersion)
                {
                    return;
                }

                if (!items.Ok || items.Value is null)
                {
                    _actionProblem = items.Problem;
                    return;
                }

                _items = items.Value;
            }

            var taxCodes = await Api.GetAllAsync<TaxCode>($"tax-codes?legalEntityId={entityId}");

            if (version != _loadVersion)
            {
                return;
            }

            if (!taxCodes.Ok || taxCodes.Value is null)
            {
                _actionProblem = taxCodes.Problem;
                return;
            }

            _taxCodes = taxCodes.Value;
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
        _selectedNote = _creditNotes.FirstOrDefault(note => note.Id == preselect);
    }

    private string PartnerLabel(Guid partnerId) => AccountingInputs.PartnerLabel(_partners, partnerId);

    private string InvoiceNumber(Guid invoiceId) =>
        _customerInvoices.FirstOrDefault(invoice => invoice.Id == invoiceId)?.DocumentNumber ?? AccountingInputs.ShortId(invoiceId);

    private void OpenNote(CustomerCreditNote note) => _selectedNote = note;

    private void CloseNote() => _selectedNote = null;

    private async Task StatusFilterChanged(string? status)
    {
        _statusFilter = status;
        await Task.CompletedTask;
    }

    private async Task PrintNoteAsync(CustomerCreditNote note)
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
            _actionProblem = await DocumentPrinter.PrintAsync(Api, JS, $"customer-credit-notes/{note.Id}/document");

            if (_actionProblem is null)
            {
                _success = UiText.T("Opened printable document for {0}.", note.DocumentNumber);
            }
        }
        finally
        {
            _printBusy = false;
        }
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
            var headers = new[] { UiText.T("Number"), UiText.T("Credit date"), UiText.T("Customer"), UiText.T("Corrects invoice"), UiText.T("Reason"), UiText.T("Net"), UiText.T("Tax"), UiText.T("Gross"), UiText.T("Status") };
            var rows = FilteredNotes
                .Select(note => (IReadOnlyList<string>)new[]
                {
                    note.DocumentNumber,
                    note.CreditDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    PartnerLabel(note.CustomerId),
                    InvoiceNumber(note.CorrectsInvoiceId),
                    note.Reason,
                    Display.Money(note.NetAmount),
                    Display.Money(note.TaxAmount),
                    Display.Money(note.GrossAmount),
                    Display.Label(note.Status),
                })
                .ToList();
            await CsvExport.DownloadAsync(JS, "customer-credit-notes", headers, rows);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task CreditNoteCreatedAsync(CustomerCreditNote note)
    {
        _success = UiText.T("Credit note {0} posted.", note.DocumentNumber);
        _selectedNote = null;
        await LoadAsync(note.LegalEntityId);
        _selectedNote = _creditNotes.FirstOrDefault(x => x.Id == note.Id);
    }
}
