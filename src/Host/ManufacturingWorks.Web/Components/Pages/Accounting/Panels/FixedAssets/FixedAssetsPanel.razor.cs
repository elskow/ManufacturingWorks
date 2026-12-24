using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.FixedAssets;

public partial class FixedAssetsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    private bool _canManage => Session.HasPermission("accounting.subledger.manage");

    private bool _canPost => Session.HasPermission("accounting.journal.post");

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private Guid? _loadedEntityId;
    private List<FixedAsset> _assets = [];
    private List<Account> _accounts = [];

    private string _code = "";
    private string _name = "";
    private string _category = "";
    private string _acquired = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _placed = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _cost = "";
    private string _salvage = "0";
    private string _lifeMonths = "60";
    private string _assetAccountId = "";
    private string _accumAccountId = "";
    private string _expenseAccountId = "";
    private string _locationNote = "";

    private string _runDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");

    private FixedAsset? _disposeAsset;
    private string _disposeDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _disposeProceeds = "0";
    private string _disposeAccountId = "";

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId == _loadedEntityId)
        {
            return;
        }

        _loadedEntityId = EntityId;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _pageProblem = null;
        _assets = [];
        _accounts = [];

        if (EntityId is not { } entityId)
        {
            _loading = false;
            return;
        }

        var assets = await Api.GetAllAsync<FixedAsset>($"fixed-assets?legalEntityId={entityId}");

        if (!assets.Ok || assets.Value is null)
        {
            _pageProblem = assets.Problem;
            _loading = false;
            return;
        }

        var accounts = await Api.GetAllAsync<Account>($"accounts?legalEntityId={entityId}");

        if (!accounts.Ok || accounts.Value is null)
        {
            _pageProblem = accounts.Problem;
            _loading = false;
            return;
        }

        _assets = assets.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
        _accounts = accounts.Value.Where(x => x.Active && x.LegalEntityId == entityId).OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
        _loading = false;
    }

    private async Task CreateAsync()
    {
        _actionProblem = null;
        _success = null;

        if (EntityId is not { } entityId)
        {
            _actionProblem = AccountingInputs.Missing("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        if (!AccountingInputs.TryPositiveMoney(_cost, Currency, out var cost))
        {
            _actionProblem = AccountingInputs.Missing("costAmount", UiText.T("Enter a positive cost amount."));
            return;
        }

        var salvageValue = 0m;

        if (!string.IsNullOrWhiteSpace(_salvage)
            && (!AccountingInputs.TrySignedAmount(_salvage, Currency, out salvageValue) || salvageValue < 0))
        {
            _actionProblem = AccountingInputs.Missing("salvageAmount", UiText.T("Enter a salvage amount of zero or more, or leave it blank."));
            return;
        }

        if (!int.TryParse(_lifeMonths.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var lifeMonths)
            || lifeMonths < 1)
        {
            _actionProblem = AccountingInputs.Missing("usefulLifeMonths", UiText.T("Enter a useful life of at least one month."));
            return;
        }

        if (!Guid.TryParse(_assetAccountId, out var assetAccountId)
            || !Guid.TryParse(_accumAccountId, out var accumAccountId)
            || !Guid.TryParse(_expenseAccountId, out var expenseAccountId))
        {
            _actionProblem = AccountingInputs.Missing("assetAccountId", UiText.T("Choose the three accounts."));
            return;
        }

        if (!DateOnly.TryParseExact(_acquired, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var acquired)
            || !DateOnly.TryParseExact(_placed, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var placed))
        {
            _actionProblem = AccountingInputs.Missing("acquisitionDate", UiText.T("Choose valid acquisition and placed-in-service dates."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<FixedAsset>(
            "fixed-assets",
            new
            {
                legalEntityId = entityId,
                code = _code.Trim(),
                name = _name.Trim(),
                category = NullIfEmpty(_category),
                acquisitionDate = acquired.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                placedInServiceDate = placed.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                costAmount = new { amount = cost.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), currency = Currency },
                salvageAmount = new { amount = salvageValue.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), currency = Currency },
                usefulLifeMonths = lifeMonths,
                assetAccountId,
                accumulatedDepreciationAccountId = accumAccountId,
                depreciationExpenseAccountId = expenseAccountId,
                locationNote = NullIfEmpty(_locationNote),
            },
            idempotencyKey: $"fixed-asset-{Guid.NewGuid():N}");

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Fixed asset {0} recorded.", result.Value.Code);
        _code = "";
        _name = "";
        _cost = "";
        await LoadAsync();
    }

    private async Task RunDepreciationAsync()
    {
        _actionProblem = null;
        _success = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (!DateOnly.TryParseExact(_runDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var asOf))
        {
            _actionProblem = AccountingInputs.Missing("asOfDate", UiText.T("Choose the depreciation date."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<FixedAssetDepreciationRun>(
            "fixed-assets/depreciation/run",
            new
            {
                legalEntityId = entityId,
                asOfDate = asOf.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            },
            idempotencyKey: $"depreciation-{entityId:N}-{asOf:yyyy-MM-dd}");

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Value.JournalNumber is { } number
            ? UiText.T("Depreciation posted as {0}.", number)
            : UiText.T("Depreciation run posted nothing; every asset is already at its carrying amount.");
        await LoadAsync();
    }

    private void BeginDispose(FixedAsset asset)
    {
        _disposeAsset = asset;
        _disposeDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
        _disposeProceeds = "0";
        _disposeAccountId = "";
        _actionProblem = null;
        _success = null;
    }

    private void CancelDispose()
    {
        _disposeAsset = null;
        _actionProblem = null;
    }

    private async Task DisposeAsync()
    {
        if (_disposeAsset is not { } asset)
        {
            return;
        }

        _actionProblem = null;
        _success = null;

        var proceedsValue = 0m;

        if (!string.IsNullOrWhiteSpace(_disposeProceeds)
            && (!AccountingInputs.TrySignedAmount(_disposeProceeds, Currency, out proceedsValue) || proceedsValue < 0))
        {
            _actionProblem = AccountingInputs.Missing("proceedsAmount", UiText.T("Enter proceeds of zero or more."));
            return;
        }

        if (!Guid.TryParse(_disposeAccountId, out var proceedsAccountId))
        {
            _actionProblem = AccountingInputs.Missing("proceedsAccountId", UiText.T("Choose the proceeds account."));
            return;
        }

        if (!DateOnly.TryParseExact(_disposeDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
        {
            _actionProblem = AccountingInputs.Missing("date", UiText.T("Choose the disposal date."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<FixedAsset>(
            $"fixed-assets/{asset.Id}/dispose",
            new
            {
                date = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                proceedsAmount = new { amount = proceedsValue.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), currency = Currency },
                proceedsAccountId,
            },
            idempotencyKey: $"dispose-{asset.Id:N}",
            ifMatch: asset.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Fixed asset {0} disposed.", asset.Code);
        _disposeAsset = null;
        await LoadAsync();
    }

    private async Task RetireAsync(FixedAsset asset)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<FixedAsset>(
            $"fixed-assets/{asset.Id}/retire",
            new { reason = UiText.T("Retired from the stock workspace.") },
            idempotencyKey: $"retire-{asset.Id:N}-{asset.Version}",
            ifMatch: asset.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Fixed asset {0} retired.", asset.Code);
        await LoadAsync();
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
