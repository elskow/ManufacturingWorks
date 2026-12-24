using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.Accounts;

public partial class AccountsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string EntityLabel { get; set; } = "";

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    private List<Account> _accounts = [];
    private bool _busy;
    private bool _exporting;
    private string _filter = "";
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _formProblem;
    private string? _success;

    private string _newAccountCode = "";
    private string _newAccountName = "";
    private string _newAccountType = "asset";
    private string _newAccountControlRole = "";

    private Guid? _loadedEntityId;
    private int _loadVersion;

    private bool _canAccountManage => Session.HasPermission("accounting.account.manage");

    private string NormalBalance => AccountingInputs.NormalBalanceFor(_newAccountType);

    private IReadOnlyList<Account> FilteredAccounts
    {
        get
        {
            var token = _filter.Trim();

            if (token.Length == 0)
            {
                return _accounts;
            }

            return _accounts
                .Where(account => account.Code.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || account.Name.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || AccountingInputs.AccountTypeLabel(account.Type).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || AccountingInputs.NormalBalanceLabel(account.NormalBalance).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || AccountingInputs.RoleLabel(account.ControlRole).Contains(token, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId || _loadedEntityId == entityId)
        {
            return;
        }

        _loadedEntityId = entityId;
        _actionProblem = null;
        _formProblem = null;
        _success = null;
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

        _accounts = accounts.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
    }

    private async Task CreateAccountAsync()
    {
        _formProblem = null;
        _actionProblem = null;
        _success = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<Account>(
            "accounts",
            new
            {
                code = _newAccountCode.Trim(),
                name = _newAccountName.Trim(),
                legalEntityId = entityId,
                type = _newAccountType,
                normalBalance = NormalBalance,
                controlRole = AccountingInputs.NullIfEmpty(_newAccountControlRole),
            },
            idempotencyKey: AccountingInputs.NewKey("account"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _success = UiText.T("Account {0} created.", result.Value.Code);
        _newAccountCode = "";
        _newAccountName = "";
        _newAccountType = "asset";
        _newAccountControlRole = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-account");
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
                UiText.T("Code"),
                UiText.T("Name"),
                UiText.T("Type"),
                UiText.T("Normal balance"),
                UiText.T("Control role"),
                UiText.T("Status"),
            };
            var rows = FilteredAccounts
                .Select(account => (IReadOnlyList<string>)new[]
                {
                    account.Code,
                    account.Name,
                    AccountingInputs.AccountTypeLabel(account.Type),
                    AccountingInputs.NormalBalanceLabel(account.NormalBalance),
                    account.ControlRole is { Length: > 0 } role ? AccountingInputs.RoleLabel(role) : "",
                    account.Active ? UiText.T("Active") : UiText.T("Inactive"),
                })
                .ToList();
            await CsvExport.DownloadAsync(JS, "chart-of-accounts", headers, rows);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task ToggleAccountAsync(Account account)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PatchAsync<Account>(
            $"accounts/{account.Id}",
            new { active = !account.Active },
            account.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Value.Active
            ? UiText.T("Account {0} activated.", result.Value.Code)
            : UiText.T("Account {0} deactivated.", result.Value.Code);
        await LoadAsync(account.LegalEntityId);
    }
}
