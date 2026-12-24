using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Pages.Accounting.Panels;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.Journals;

public partial class JournalCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public IReadOnlyList<Account> Accounts { get; set; } = [];

    [Parameter] public EventCallback<JournalEntry> OnCreated { get; set; }

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private string _journalDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _journalCurrency = "";
    private string _journalReason = "";
    private List<JournalLineDraft> _journalDraftLines = [new(), new()];
    private string? _journalKey;

    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;

    private IEnumerable<Account> ActiveAccounts =>
        Accounts.Where(x => x.Active && !IsRestricted(x)).OrderBy(x => x.Code, StringComparer.Ordinal);

    private static bool IsRestricted(Account account) =>
        account.ControlRole?.Trim().ToLowerInvariant() is "ar" or "ap" or "inventory" or "wip" or "gr_ir" or "production_variance";

    private decimal DraftDebit =>
        _journalDraftLines.Sum(line => AccountingInputs.TryPositiveMoney(line.Debit, _journalCurrency, out var value) ? value : 0m);

    private decimal DraftCredit =>
        _journalDraftLines.Sum(line => AccountingInputs.TryPositiveMoney(line.Credit, _journalCurrency, out var value) ? value : 0m);

    private bool IsDraftBalanced => DraftDebit > 0 && DraftDebit == DraftCredit;

    protected override void OnParametersSet()
    {
        if (EntityId is { } entityId && _loadedEntityId != entityId)
        {
            _loadedEntityId = entityId;
            _problem = null;
        }

        _journalCurrency = Currency;
    }

    private void AddJournalLine() => _journalDraftLines.Add(new JournalLineDraft());

    private void RemoveJournalLine(JournalLineDraft line)
    {
        if (line is null)
        {
            return;
        }

        _journalDraftLines.Remove(line);
    }

    private async Task CreateJournalAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_journalDraftLines.Count < 2)
        {
            _problem = AccountingInputs.Missing("lines", UiText.T("A journal entry requires at least two lines."));
            return;
        }

        if (!DateOnly.TryParse(_journalDate, CultureInfo.InvariantCulture, out _))
        {
            _problem = AccountingInputs.Missing("entryDate", UiText.T("Enter the entry date as yyyy-MM-dd."));
            return;
        }

        var currency = _journalCurrency.Trim().ToUpperInvariant();

        if (currency.Length != 3)
        {
            _problem = AccountingInputs.Missing("currency", UiText.T("Enter a three-letter currency code."));
            return;
        }

        var lines = new List<object>();
        decimal totalDebit = 0;
        decimal totalCredit = 0;

        foreach (var draft in _journalDraftLines)
        {
            if (string.IsNullOrWhiteSpace(draft.AccountCode))
            {
                _problem = AccountingInputs.Missing("lines.accountCode", UiText.T("Choose an account on every line."));
                return;
            }

            var hasDebit = AccountingInputs.TryAmount(draft.Debit, currency, out var debit);
            var hasCredit = AccountingInputs.TryAmount(draft.Credit, currency, out var credit);

            if (hasDebit == hasCredit)
            {
                _problem = AccountingInputs.Missing("lines.amount", UiText.T("Enter exactly one of debit or credit on every line."));
                return;
            }

            totalDebit += hasDebit ? decimal.Parse(debit, CultureInfo.InvariantCulture) : 0;
            totalCredit += hasCredit ? decimal.Parse(credit, CultureInfo.InvariantCulture) : 0;

            lines.Add(new
            {
                accountCode = draft.AccountCode.Trim(),
                debit = new { amount = hasDebit ? debit : "0.0000", currency },
                credit = new { amount = hasCredit ? credit : "0.0000", currency },
                dimensions = new Dictionary<string, string>(),
                description = AccountingInputs.NullIfEmpty(draft.Description),
            });
        }

        if (totalDebit != totalCredit)
        {
            _problem = AccountingInputs.Missing("lines", UiText.T("Total debit must equal total credit."));
            return;
        }

        _busy = true;
        _journalKey ??= AccountingInputs.NewKey("journal_entry");

        var result = await Api.PostAsync<JournalEntry>(
            "journal-entries",
            new
            {
                legalEntityId = entityId,
                entryDate = _journalDate,
                currency,
                reason = _journalReason.Trim(),
                lines,
            },
            idempotencyKey: _journalKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _journalKey = null;
        _journalReason = "";
        _journalDraftLines = [new(), new()];
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-manual-journal");
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed class JournalLineDraft
    {
        public string AccountCode { get; set; } = "";

        public string Description { get; set; } = "";

        public string Debit { get; set; } = "";

        public string Credit { get; set; } = "";
    }
}
