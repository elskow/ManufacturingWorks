using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.PostingRules;

public partial class PostingRulesPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    private List<Account> _accounts = [];
    private List<PostingRule> _postingRules = [];
    private List<PostingEvent> _events = [];
    private PostingRule? _selectedRule;
    private PostingRule? _historyRule;
    private List<PostingRuleHistoryVersion> _historyVersions = [];
    private bool _historyLoading;
    private ApiProblem? _historyProblem;
    private bool _busy;
    private bool _exporting;
    private string _filter = "";
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _ruleProblem;
    private ApiProblem? _newRuleProblem;
    private string? _success;

    private string _newPostingEvent = "";
    private string _newPostingDebit = "";
    private string _newPostingCredit = "";
    private string _newPostingControl = "";

    private string _ruleDebitCode = "";
    private string _ruleCreditCode = "";
    private string _ruleControlCode = "";

    private Guid? _loadedEntityId;
    private int _loadVersion;

    private bool _canAccountManage => Session.HasPermission("accounting.account.manage");

    private IEnumerable<Account> ActiveAccounts =>
        _accounts.Where(x => x.Active).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Account> ControlAccounts =>
        ActiveAccounts.Where(x => !string.IsNullOrWhiteSpace(x.ControlRole));

    private PostingEvent? SelectedNewEvent =>
        _events.FirstOrDefault(entry => string.Equals(entry.EventType, _newPostingEvent, StringComparison.Ordinal));

    private IReadOnlyList<PostingRule> FilteredRules
    {
        get
        {
            var token = _filter.Trim();

            if (token.Length == 0)
            {
                return _postingRules;
            }

            return _postingRules
                .Where(rule => EventLabel(rule.SourceEventType).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || EventModule(rule.SourceEventType).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || AccountLabel(rule.DebitAccountCode).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || AccountLabel(rule.CreditAccountCode).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || AccountLabel(rule.ControlAccountCode).Contains(token, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    private bool HasRuleChanges =>
        _selectedRule is { } rule
        && (!string.Equals(_ruleDebitCode.Trim(), rule.DebitAccountCode, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_ruleCreditCode.Trim(), rule.CreditAccountCode, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_ruleControlCode.Trim(), rule.ControlAccountCode ?? "", StringComparison.OrdinalIgnoreCase));

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId || _loadedEntityId == entityId)
        {
            return;
        }

        _loadedEntityId = entityId;
        _actionProblem = null;
        _ruleProblem = null;
        _newRuleProblem = null;
        _success = null;
        _selectedRule = null;
        _filter = "";
        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _pageProblem = null;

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

        var rules = await Api.GetAllAsync<PostingRule>($"posting-rules?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!rules.Ok || rules.Value is null)
        {
            _pageProblem = rules.Problem;
            return;
        }

        var events = await Api.GetAsync<List<PostingEvent>>("posting-rules/events");

        if (version != _loadVersion)
        {
            return;
        }

        _accounts = accounts.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
        _postingRules = rules.Value.OrderBy(x => x.SourceEventType, StringComparer.Ordinal).ToList();
        _events = events.Ok && events.Value is not null ? events.Value : [];
    }

    private PostingEvent? EventDefinition(string eventType) =>
        _events.FirstOrDefault(entry => string.Equals(entry.EventType, eventType, StringComparison.Ordinal));

    private string EventLabel(string eventType) =>
        AccountingInputs.PostingEventLabel(eventType, EventDefinition(eventType)?.Label);

    private string EventModule(string eventType) =>
        AccountingInputs.ModuleLabel(EventDefinition(eventType)?.Module ?? "other");

    private string AccountLabel(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "—";
        }

        var account = _accounts.FirstOrDefault(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase));
        return account is null ? code : $"{account.Code} · {account.Name}";
    }

    private async Task SelectRuleVersionAsync(PostingRule rule)
    {
        _selectedRule = rule;
        _ruleDebitCode = rule.DebitAccountCode;
        _ruleCreditCode = rule.CreditAccountCode;
        _ruleControlCode = rule.ControlAccountCode ?? "";
        _ruleProblem = null;
        await JS.InvokeVoidAsync("mwShell.openCreatePanel", "create-posting-rule-version");
    }

    private async Task CloseRuleVersionAsync()
    {
        _selectedRule = null;
        _ruleProblem = null;
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-posting-rule-version");
    }

    private async Task OpenHistoryAsync(PostingRule rule)
    {
        _historyRule = rule;
        _historyVersions = [];
        _historyProblem = null;
        _historyLoading = true;
        await JS.InvokeVoidAsync("mwShell.openCreatePanel", "posting-rule-history");

        var result = await Api.GetAsync<List<PostingRuleHistoryVersion>>($"posting-rules/{rule.Id}/versions");

        _historyLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _historyProblem = result.Problem;
            return;
        }

        _historyVersions = result.Value
            .OrderByDescending(version => version.Version)
            .ToList();
    }

    private async Task CloseHistoryAsync()
    {
        _historyRule = null;
        _historyVersions = [];
        _historyProblem = null;
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "posting-rule-history");
    }

    private async Task CreatePostingRuleAsync()
    {
        _newRuleProblem = null;
        _actionProblem = null;
        _success = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PostingRule>(
            "posting-rules",
            new
            {
                legalEntityId = entityId,
                sourceEventType = _newPostingEvent.Trim(),
                debitAccountCode = _newPostingDebit.Trim(),
                creditAccountCode = _newPostingCredit.Trim(),
                controlAccountCode = AccountingInputs.NullIfEmpty(_newPostingControl),
            },
            idempotencyKey: AccountingInputs.NewKey("posting_rule"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _newRuleProblem = result.Problem;
            return;
        }

        _success = UiText.T("Posting rule for {0} created at version {1}.", EventLabel(result.Value.SourceEventType), result.Value.ActiveVersion);
        _newPostingEvent = "";
        _newPostingDebit = "";
        _newPostingCredit = "";
        _newPostingControl = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-posting-rule");
        await LoadAsync(entityId);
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
            var headers = new[]
            {
                UiText.T("Module"),
                UiText.T("Event"),
                UiText.T("Debit account"),
                UiText.T("Credit account"),
                UiText.T("Control account"),
                UiText.T("Version"),
                UiText.T("Effective from"),
            };
            var rows = FilteredRules
                .Select(rule => (IReadOnlyList<string>)new[]
                {
                    EventModule(rule.SourceEventType),
                    EventLabel(rule.SourceEventType),
                    AccountLabel(rule.DebitAccountCode),
                    AccountLabel(rule.CreditAccountCode),
                    AccountLabel(rule.ControlAccountCode),
                    rule.ActiveVersion.ToString(),
                    rule.EffectiveFrom.ToString("O"),
                })
                .ToList();
            await CsvExport.DownloadAsync(JS, "posting-rules", headers, rows);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task CreateRuleVersionAsync()
    {
        _ruleProblem = null;
        _actionProblem = null;
        _success = null;

        if (_selectedRule is not { } rule)
        {
            return;
        }

        if (!HasRuleChanges)
        {
            _ruleProblem = new ApiProblem("WEB_VALIDATION_FAILED", UiText.T("Change at least one account before activating a new version."), 400, new Dictionary<string, string>());
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<PostingRuleVersion>(
            $"posting-rules/{rule.Id}/versions",
            new
            {
                debitAccountCode = _ruleDebitCode.Trim(),
                creditAccountCode = _ruleCreditCode.Trim(),
                controlAccountCode = AccountingInputs.NullIfEmpty(_ruleControlCode),
            },
            idempotencyKey: AccountingInputs.NewKey("posting_rule_version"),
            ifMatch: rule.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _ruleProblem = result.Problem;
            return;
        }

        _success = UiText.T("Posting rule {0} version {1} activated.", EventLabel(result.Value.SourceEventType), result.Value.Version);
        _selectedRule = null;
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-posting-rule-version");
        await LoadAsync(rule.LegalEntityId);
    }
}
