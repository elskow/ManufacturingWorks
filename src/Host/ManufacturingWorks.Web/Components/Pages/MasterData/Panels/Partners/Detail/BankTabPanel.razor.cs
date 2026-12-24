using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using ManufacturingWorks.Web;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Components.Layout;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData.Panels.Partners.Detail;

public partial class BankTabPanel
{
    [Parameter] public BusinessPartner? Selected { get; set; }

    [Parameter] public IReadOnlyList<BusinessPartnerBankAccount> BankAccounts { get; set; } = [];

    [Parameter] public bool CanManage { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback OnReloadRequested { get; set; }

    private bool _busy;
    private IReadOnlyList<BusinessPartnerBankAccount> _bankAccounts = [];

    private async Task SetActionProblemAsync(ApiProblem? problem) =>
        await ActionProblemChanged.InvokeAsync(problem);

    private async Task SetSuccessAsync(string? success) =>
        await SuccessChanged.InvokeAsync(success);

    private async Task ClearParentAlertsAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
    }

    protected override void OnParametersSet() =>
        _bankAccounts = BankAccounts;

    private async Task ReloadAsync() =>
        await OnReloadRequested.InvokeAsync();
    private bool _showInactiveBankAccounts;
    private string _newBankName = "";
    private string _newBankAccountNumber = "";
    private string _newBankAccountHolderName = "";
    private string _newBankBranch = "";
    private string _newBankSwift = "";
    private string _newBankCurrency = "";
    private bool _newBankPrimary;
    private Guid? _editingBankAccountId;
    private int _editingBankAccountVersion;
    private string _editBankName = "";
    private string _editBankAccountNumber = "";
    private string _editBankAccountHolderName = "";
    private string _editBankBranch = "";
    private string _editBankSwift = "";
    private string _editBankCurrency = "";
    private bool _editBankPrimary;
    private bool _editBankActive = true;
    private IEnumerable<BusinessPartnerBankAccount> VisibleBankAccounts =>
        _bankAccounts
            .Where(x => _showInactiveBankAccounts || x.IsActive)
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.BankName, StringComparer.Ordinal)
            .ThenBy(x => x.Id);
    private void ResetBankAccountEdit()
    {
        _editingBankAccountId = null;
        _editingBankAccountVersion = 0;
        _editBankName = "";
        _editBankAccountNumber = "";
        _editBankAccountHolderName = "";
        _editBankBranch = "";
        _editBankSwift = "";
        _editBankCurrency = "";
        _editBankPrimary = false;
        _editBankActive = true;
    }
    private async Task StartEditBankAccountAsync(BusinessPartnerBankAccount account)
    {
        await ClearParentAlertsAsync();
        _editingBankAccountId = account.Id;
        _editingBankAccountVersion = account.Version;
        _editBankName = account.BankName;
        _editBankAccountNumber = account.AccountNumber;
        _editBankAccountHolderName = account.AccountHolderName;
        _editBankBranch = account.Branch ?? "";
        _editBankSwift = account.SwiftCode ?? "";
        _editBankCurrency = account.CurrencyCode ?? "";
        _editBankPrimary = account.IsPrimary;
        _editBankActive = account.IsActive;
    }
    private async Task CancelEditBankAccountAsync()
    {
        ResetBankAccountEdit();
        await SetActionProblemAsync(null);
    }
    private async Task CreateBankAccountAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_newBankName)
            || string.IsNullOrWhiteSpace(_newBankAccountNumber)
            || string.IsNullOrWhiteSpace(_newBankAccountHolderName))
        {
            await SetActionProblemAsync(Missing("bankName", UiText.T("Bank name, account number, and account holder are required.")));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<BusinessPartnerBankAccount>(
            $"business-partners/{selected.Id}/bank-accounts",
            new
            {
                bankName = _newBankName.Trim(),
                accountNumber = _newBankAccountNumber.Trim(),
                accountHolderName = _newBankAccountHolderName.Trim(),
                branch = NullIfEmpty(_newBankBranch),
                swiftCode = NullIfEmpty(_newBankSwift),
                currencyCode = NullIfEmpty(_newBankCurrency),
                isPrimary = _newBankPrimary,
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        _newBankName = "";
        _newBankAccountNumber = "";
        _newBankAccountHolderName = "";
        _newBankBranch = "";
        _newBankSwift = "";
        _newBankCurrency = "";
        _newBankPrimary = false;
        await SetSuccessAsync(UiText.T("Bank account added."));
        await ReloadAsync();
    }
    private async Task SaveBankAccountAsync()
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected || _editingBankAccountId is not { } bankAccountId)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_editBankName)
            || string.IsNullOrWhiteSpace(_editBankAccountNumber)
            || string.IsNullOrWhiteSpace(_editBankAccountHolderName))
        {
            await SetActionProblemAsync(Missing("bankName", UiText.T("Bank name, account number, and account holder are required.")));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<BusinessPartnerBankAccount>(
            $"business-partners/{selected.Id}/bank-accounts/{bankAccountId}",
            new
            {
                bankName = _editBankName.Trim(),
                accountNumber = _editBankAccountNumber.Trim(),
                accountHolderName = _editBankAccountHolderName.Trim(),
                branch = NullIfEmpty(_editBankBranch),
                swiftCode = NullIfEmpty(_editBankSwift),
                currencyCode = NullIfEmpty(_editBankCurrency),
                isPrimary = _editBankPrimary,
                isActive = _editBankActive,
            },
            _editingBankAccountVersion);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Bank account updated."));
        ResetBankAccountEdit();
        await ReloadAsync();
    }
    private async Task SetBankAccountPrimaryAsync(BusinessPartnerBankAccount account)
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<BusinessPartnerBankAccount>(
            $"business-partners/{selected.Id}/bank-accounts/{account.Id}",
            new { isPrimary = true },
            account.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Primary bank account updated."));
        await ReloadAsync();
    }
    private async Task DeleteBankAccountAsync(BusinessPartnerBankAccount account)
    {
        await ClearParentAlertsAsync();

        if (Selected is not { } selected)
        {
            return;
        }

        _busy = true;
        var result = await Api.DeleteAsync(
            $"business-partners/{selected.Id}/bank-accounts/{account.Id}",
            account.Version);
        _busy = false;

        if (!result.Ok)
        {
            await SetActionProblemAsync(result.Problem);
            return;
        }

        await SetSuccessAsync(UiText.T("Bank account deleted."));

        if (_editingBankAccountId == account.Id)
        {
            ResetBankAccountEdit();
        }

        await ReloadAsync();
    }
    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
