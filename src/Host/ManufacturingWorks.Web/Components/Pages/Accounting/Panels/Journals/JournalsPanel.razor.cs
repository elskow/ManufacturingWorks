using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.Journals;

public partial class JournalsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public string EntityLabel { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? PreselectJournal { get; set; }

    private List<JournalEntry> _journals = [];
    private List<Account> _accounts = [];
    private List<PostingEvent> _events = [];
    private string _journalFilter = "";
    private string? _journalStatusFilter;
    private int _journalPage = 1;
    private int _journalPageSize = 20;
    private string _journalSort = "date";
    private bool _journalSortDescending = true;
    private JournalEntry? _selectedJournal;
    private bool _exportingJournals;
    private JournalEntry? _reversalJournal;
    private string _reversalDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _reversalReason = "";
    private string? _reversalKey;
    private bool _busy;
    private bool _preselectApplied;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadVersion;

    private bool CanJournalManage => Session.HasPermission("accounting.journal.manage");
    private bool CanJournalPost => Session.HasPermission("accounting.journal.post");

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId || _loadedEntityId == entityId)
        {
            return;
        }

        _loadedEntityId = entityId;
        _actionProblem = null;
        _success = null;
        _selectedJournal = null;
        _reversalJournal = null;
        _journalStatusFilter = null;
        _journalPage = 1;
        _journalSort = "date";
        _journalSortDescending = true;
        _preselectApplied = false;
        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _pageProblem = null;

        var journals = await Api.GetAllAsync<JournalEntry>($"journal-entries?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!journals.Ok || journals.Value is null)
        {
            _pageProblem = journals.Problem;
            return;
        }

        var accounts = await Api.GetAllAsync<Account>($"accounts?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!accounts.Ok || accounts.Value is null)
        {
            _pageProblem = accounts.Problem;
            return;
        }

        var events = await Api.GetAsync<List<PostingEvent>>("posting-rules/events");

        if (version != _loadVersion)
        {
            return;
        }

        _journals = journals.Value;
        _accounts = accounts.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
        _events = events.Ok && events.Value is not null ? events.Value : [];
        ApplyPreselect();
    }

    private void ApplyPreselect()
    {
        if (_preselectApplied || PreselectJournal is not { } preselect)
        {
            return;
        }

        _preselectApplied = true;
        var index = _journals.FindIndex(entry => entry.Id == preselect);

        if (index < 0)
        {
            return;
        }

        _selectedJournal = _journals[index];
        _journalPage = (index / _journalPageSize) + 1;
    }

    private string EventLabel(string eventType) =>
        AccountingInputs.PostingEventLabel(
            eventType,
            _events.FirstOrDefault(entry => string.Equals(entry.EventType, eventType, StringComparison.Ordinal))?.Label);

    private List<(string Status, int Count)> JournalStatusGroups =>
        _journals.GroupBy(entry => entry.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<JournalEntry> FilteredJournals
    {
        get
        {
            var scoped = _journalStatusFilter is { } status
                ? _journals.Where(entry => entry.Status == status)
                : _journals;
            var query = _journalFilter.Trim();
            var entries = query.Length == 0
                ? scoped.ToList()
                : scoped.Where(entry => MatchesJournal(entry, query)).ToList();
            return SortJournals(entries);
        }
    }

    private List<JournalEntry> SortJournals(List<JournalEntry> entries) =>
        _journalSort switch
        {
            "debit" => _journalSortDescending
                ? entries.OrderByDescending(x => x.TotalDebit.AmountValue).ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal).ToList()
                : entries.OrderBy(x => x.TotalDebit.AmountValue).ThenBy(x => x.DocumentNumber, StringComparer.Ordinal).ToList(),
            "credit" => _journalSortDescending
                ? entries.OrderByDescending(x => x.TotalCredit.AmountValue).ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal).ToList()
                : entries.OrderBy(x => x.TotalCredit.AmountValue).ThenBy(x => x.DocumentNumber, StringComparer.Ordinal).ToList(),
            "status" => _journalSortDescending
                ? entries.OrderByDescending(x => x.Status, StringComparer.Ordinal).ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal).ToList()
                : entries.OrderBy(x => x.Status, StringComparer.Ordinal).ThenBy(x => x.DocumentNumber, StringComparer.Ordinal).ToList(),
            _ => _journalSortDescending
                ? entries.OrderByDescending(x => x.EntryDate).ThenByDescending(x => x.DocumentNumber, StringComparer.Ordinal).ToList()
                : entries.OrderBy(x => x.EntryDate).ThenBy(x => x.DocumentNumber, StringComparer.Ordinal).ToList()
        };

    private static (decimal Debit, decimal Credit, string Currency) JournalTotals(IReadOnlyList<JournalEntry> entries) =>
        (
            entries.Sum(entry => entry.TotalDebit.AmountValue),
            entries.Sum(entry => entry.TotalCredit.AmountValue),
            entries.FirstOrDefault()?.TotalDebit.Currency ?? ""
        );

    private int JournalPageCount =>
        Math.Max(1, (int)Math.Ceiling(FilteredJournals.Count / (double)_journalPageSize));

    private int JournalPage => Math.Clamp(_journalPage, 1, JournalPageCount);

    private List<JournalEntry> VisibleJournals
    {
        get
        {
            var entries = FilteredJournals;
            var page = Math.Clamp(_journalPage, 1, Math.Max(1, (int)Math.Ceiling(entries.Count / (double)_journalPageSize)));
            return entries.Skip((page - 1) * _journalPageSize).Take(_journalPageSize).ToList();
        }
    }

    private Task JournalStatusChangedAsync(string? status)
    {
        _journalStatusFilter = status;
        _journalPage = 1;
        return Task.CompletedTask;
    }

    private Task JournalPageChangedAsync(int page)
    {
        _journalPage = page;
        return Task.CompletedTask;
    }

    private Task JournalPageSizeChangedAsync(int size)
    {
        _journalPageSize = size;
        _journalPage = 1;
        return Task.CompletedTask;
    }

    private void ResetJournalPage() => _journalPage = 1;

    private void SortJournal(string field)
    {
        if (_journalSort == field)
        {
            _journalSortDescending = !_journalSortDescending;
        }
        else
        {
            _journalSort = field;
            _journalSortDescending = field is "date" or "debit" or "credit";
        }

        _journalPage = 1;
    }

    private void SortJournalByDate() => SortJournal("date");

    private void SortJournalByStatus() => SortJournal("status");

    private void SortJournalByDebit() => SortJournal("debit");

    private void SortJournalByCredit() => SortJournal("credit");

    private string JournalSortAria(string field) =>
        _journalSort != field
            ? "none"
            : _journalSortDescending ? "descending" : "ascending";

    private bool MatchesJournal(JournalEntry entry, string query) =>
        entry.DocumentNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
        || AccountingInputs.StatusLabel(entry.Status).Contains(query, StringComparison.OrdinalIgnoreCase)
        || EventLabel(entry.EventType).Contains(query, StringComparison.OrdinalIgnoreCase)
        || AccountingInputs.ModuleLabel(entry.Source.Module).Contains(query, StringComparison.OrdinalIgnoreCase)
        || AccountingInputs.DocumentTypeLabel(entry.Source.DocumentType).Contains(query, StringComparison.OrdinalIgnoreCase)
        || (entry.Source.DocumentNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || Display.Money(entry.TotalDebit).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Money(entry.TotalCredit).Contains(query, StringComparison.OrdinalIgnoreCase);

    private void SelectJournal(JournalEntry entry) =>
        _selectedJournal = _selectedJournal?.Id == entry.Id ? null : entry;

    private int SelectedJournalIndex =>
        _selectedJournal is null ? -1 : FilteredJournals.FindIndex(entry => entry.Id == _selectedJournal.Id);

    private string JournalPosition =>
        SelectedJournalIndex is var index && index >= 0
            ? $"{index + 1} / {FilteredJournals.Count}"
            : "";

    private async Task ExportJournalsAsync()
    {
        if (_exportingJournals)
        {
            return;
        }

        _exportingJournals = true;
        var headers = new[]
        {
            UiText.T("Number"),
            UiText.T("Date"),
            UiText.T("Status"),
            UiText.T("Event"),
            UiText.T("Currency"),
            UiText.T("Debit"),
            UiText.T("Credit"),
            UiText.T("Source type"),
            UiText.T("Source number"),
            UiText.T("Posted at"),
            UiText.T("Reverses"),
            UiText.T("Lines"),
            UiText.T("Reason"),
            UiText.T("Correlation id")
        };

        var rows = FilteredJournals
            .Select(entry => (IReadOnlyList<string>)new[]
            {
                entry.DocumentNumber,
                entry.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                entry.Status,
                EventLabel(entry.EventType),
                entry.Currency,
                Display.Money(entry.TotalDebit),
                Display.Money(entry.TotalCredit),
                entry.Source.DocumentType,
                entry.Source.DocumentNumber ?? "",
                entry.PostedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "",
                entry.ReversesEntryId?.ToString() ?? "",
                entry.Lines.Count.ToString(CultureInfo.InvariantCulture),
                entry.Reason ?? "",
                entry.CorrelationId ?? ""
            })
            .ToList();

        var fileName = $"journal-entries-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
        await Js.InvokeVoidAsync("mwShell.downloadText", fileName, CsvExport.Build(headers, rows), "text/csv;charset=utf-8");
        _exportingJournals = false;
    }

    private void StepJournal(int delta)
    {
        var entries = FilteredJournals;
        var index = SelectedJournalIndex;

        if (index < 0)
        {
            return;
        }

        var next = Math.Clamp(index + delta, 0, entries.Count - 1);

        if (next == index)
        {
            return;
        }

        _selectedJournal = entries[next];
        _journalPage = (next / _journalPageSize) + 1;
    }

    private async Task PostJournalAsync(JournalEntry entry)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<JournalEntry>(
            $"journal-entries/{entry.Id}/post",
            idempotencyKey: AccountingInputs.NewKey("journal_post"),
            ifMatch: entry.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Journal {0} posted.", result.Value.DocumentNumber);
        await LoadAsync(entry.LegalEntityId);
        _selectedJournal = _journals.FirstOrDefault(x => x.Id == entry.Id);
    }

    private async Task StartReversal(JournalEntry entry)
    {
        _actionProblem = null;
        _reversalJournal = entry;
        _selectedJournal = null;
        _reversalDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _reversalReason = "";
        await Js.InvokeVoidAsync("mwShell.openCreatePanel", "reverse-journal");
    }

    private async Task CancelReversal()
    {
        _reversalJournal = null;
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "reverse-journal");
    }

    private async Task ReverseJournalAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_reversalJournal is not { } entry)
        {
            return;
        }

        if (!DateOnly.TryParse(_reversalDate, CultureInfo.InvariantCulture, out _))
        {
            _actionProblem = AccountingInputs.Missing("reversalDate", UiText.T("Enter the reversal date as yyyy-MM-dd."));
            return;
        }

        var reason = _reversalReason.Trim();

        if (reason.Length == 0)
        {
            _actionProblem = AccountingInputs.Missing("reason", UiText.T("Enter a reason for the reversal."));
            return;
        }

        _busy = true;
        _reversalKey ??= AccountingInputs.NewKey("journal_reverse");

        var result = await Api.PostAsync<JournalEntry>(
            $"journal-entries/{entry.Id}/reverse",
            new { reversalDate = _reversalDate, reason },
            idempotencyKey: _reversalKey,
            ifMatch: entry.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Reversal {0} posted.", result.Value.DocumentNumber);
        _reversalKey = null;
        _reversalJournal = null;
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "reverse-journal");
        await LoadAsync(entry.LegalEntityId);
        _selectedJournal = _journals.FirstOrDefault(x => x.Id == result.Value.Id);
    }

    private async Task JournalCreatedAsync(JournalEntry entry)
    {
        _success = UiText.T("Journal {0} created as a draft.", entry.DocumentNumber);
        await LoadAsync(entry.LegalEntityId);
        _selectedJournal = _journals.FirstOrDefault(x => x.Id == entry.Id);
    }
}
