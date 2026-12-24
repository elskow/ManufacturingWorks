using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.SupplierNotes;

public partial class SupplierNotesPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? PreselectDocument { get; set; }

    private List<SupplierNote> _notes = [];
    private List<SupplierInvoice> _supplierInvoices = [];
    private List<BusinessPartner> _partners = [];
    private List<Item> _items = [];
    private List<TaxCode> _taxCodes = [];
    private SupplierNote? _selectedNote;
    private bool _preselectApplied;
    private string _filter = "";
    private string? _statusFilter;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private string? _postKey;
    private bool _busy;

    private Guid? _loadedEntityId;
    private int _loadVersion;
    private bool _wasActive;

    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");

    private bool _canLedgerPost => Session.HasPermission("accounting.ledger.post");

    private IReadOnlyList<(string Status, int Count)> NoteStatusGroups =>
        _notes
            .GroupBy(note => note.Status, StringComparer.Ordinal)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .OrderBy(item => item.Status, StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<SupplierNote> FilteredNotes
    {
        get
        {
            var token = _filter.Trim();

            return _notes
                .Where(note => _statusFilter is null || note.Status == _statusFilter)
                .Where(note => token.Length == 0
                    || note.DocumentNumber.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || PartnerLabel(note.SupplierId).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || InvoiceNumber(note.CorrectsInvoiceId).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || KindLabel(note.Kind).Contains(token, StringComparison.OrdinalIgnoreCase)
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
            _notes = [];
            _supplierInvoices = [];
            _selectedNote = null;
            _preselectApplied = false;
            _filter = "";
            _statusFilter = null;
            _postKey = null;
        }

        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _pageProblem = null;

        var notes = await Api.GetAllAsync<SupplierNote>($"supplier-notes?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!notes.Ok || notes.Value is null)
        {
            _pageProblem = notes.Problem;
            return;
        }

        _notes = notes.Value
            .OrderByDescending(x => x.NoteDate)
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

        if (invoices.Ok && invoices.Value is not null)
        {
            _supplierInvoices = invoices.Value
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

        await ApplyPreselectAsync();
    }

    private async Task ApplyPreselectAsync()
    {
        if (_preselectApplied || PreselectDocument is not { } preselect)
        {
            return;
        }

        _preselectApplied = true;
        var note = _notes.FirstOrDefault(candidate => candidate.Id == preselect);

        if (note is not null)
        {
            await OpenNoteAsync(note, reportProblem: false);
        }
    }

    private string PartnerLabel(Guid partnerId) => AccountingInputs.PartnerLabel(_partners, partnerId);

    private string InvoiceNumber(Guid invoiceId) =>
        _supplierInvoices.FirstOrDefault(invoice => invoice.Id == invoiceId)?.DocumentNumber ?? AccountingInputs.ShortId(invoiceId);

    private static string KindLabel(string kind) =>
        kind == "credit" ? UiText.T("Credit note (SCN)") : UiText.T("Debit note (SDN)");

    private async Task OpenNoteAsync(SupplierNote note)
    {
        await OpenNoteAsync(note, reportProblem: true);
    }

    private async Task OpenNoteAsync(SupplierNote note, bool reportProblem)
    {
        _actionProblem = null;
        _postKey = null;
        _selectedNote = note;

        var result = await Api.GetAsync<SupplierNote>($"supplier-notes/{note.Id}");

        if (result.Ok && result.Value is not null)
        {
            _selectedNote = result.Value;
            var index = _notes.FindIndex(x => x.Id == result.Value.Id);

            if (index >= 0)
            {
                _notes[index] = result.Value;
            }
        }
        else if (reportProblem && result.Problem is not null)
        {
            _actionProblem = result.Problem;
        }
    }

    private void CloseNote()
    {
        _selectedNote = null;
        _postKey = null;
    }

    private async Task StatusFilterChanged(string? status)
    {
        _statusFilter = status;
        await Task.CompletedTask;
    }

    private async Task PostNoteAsync(SupplierNote note)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var key = _postKey ??= AccountingInputs.NewKey("supplier-note-post");

        var result = await Api.PostAsync<SupplierNote>(
            $"supplier-notes/{note.Id}/post",
            new { },
            idempotencyKey: key,
            ifMatch: note.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var posted = result.Value;
        _postKey = null;
        _success = UiText.T("Supplier {0} note {1} posted.", posted.Kind == "credit" ? UiText.T("credit") : UiText.T("debit"), posted.DocumentNumber);
        _selectedNote = posted;
        await LoadAsync(posted.LegalEntityId);
        _selectedNote = _notes.FirstOrDefault(x => x.Id == posted.Id) ?? posted;
    }

    private async Task SupplierNoteCreatedAsync(SupplierNote note)
    {
        _success = UiText.T("Draft supplier {0} note {1} created.", note.Kind == "credit" ? UiText.T("credit") : UiText.T("debit"), note.DocumentNumber);
        _selectedNote = null;
        await LoadAsync(note.LegalEntityId);
        _selectedNote = _notes.FirstOrDefault(x => x.Id == note.Id) ?? note;
    }
}
