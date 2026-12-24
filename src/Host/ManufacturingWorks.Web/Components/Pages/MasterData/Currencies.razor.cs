using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class Currencies
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<Currency> _currencies = [];

    private List<ExchangeRate> _rates = [];

    private string _rateFrom = "USD";
    private string _rateTo = "IDR";
    private string _rateValue = "";
    private DateTime _rateEffectiveOn = DateTime.UtcNow.Date;

    private string _newCode = "";
    private string _newMinorUnits = "2";
    private bool _newIsActive = true;

    private string? _editingCode;
    private string _editMinorUnits = "";
    private bool _editIsActive;

    private bool _canManage => Session.HasPermission("masterdata.item.manage");

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            _loading = false;
            return;
        }

        await LoadAsync();
        _loading = false;
    }

    private async Task LoadAsync()
    {
        _pageProblem = null;

        var currencies = await Api.GetAllAsync<Currency>("currencies");

        if (!currencies.Ok || currencies.Value is null)
        {
            _pageProblem = currencies.Problem;
            return;
        }

        _currencies = currencies.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();

        var rates = await Api.GetAllAsync<ExchangeRate>("exchange-rates");

        if (!rates.Ok || rates.Value is null)
        {
            _pageProblem = rates.Problem;
            return;
        }

        _rates = rates.Value
            .OrderByDescending(x => x.EffectiveFrom, StringComparer.Ordinal)
            .ThenBy(x => x.FromCurrency, StringComparer.Ordinal)
            .ToList();
    }

    private async Task CreateRateAsync()
    {
        _actionProblem = null;
        _success = null;

        if (!decimal.TryParse(_rateValue.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate)
            || rate <= 0)
        {
            _actionProblem = FieldProblem("rate", UiText.T("Enter an exchange rate greater than zero."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<ExchangeRate>(
            "exchange-rates",
            new
            {
                fromCurrency = _rateFrom,
                toCurrency = _rateTo,
                rate = rate.ToString("0.00000000", CultureInfo.InvariantCulture),
                effectiveFrom = _rateEffectiveOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Exchange rate {0}->{1} {2} effective {3} recorded.", result.Value.FromCurrency, result.Value.ToCurrency, result.Value.Rate, result.Value.EffectiveFrom);
        _rateValue = "";
        await LoadAsync();
    }

    private async Task CreateAsync()
    {
        _actionProblem = null;
        _success = null;

        if (!int.TryParse(_newMinorUnits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minorUnits)
            || minorUnits is < 0 or > 3)
        {
            _actionProblem = FieldProblem("minorUnits", UiText.T("Minor units are between 0 and 3."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<Currency>(
            "currencies",
            new
            {
                code = _newCode.Trim().ToUpperInvariant(),
                minorUnits,
                isActive = _newIsActive,
            });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Currency {0} created.", result.Value.Code);
        _newCode = "";
        _newMinorUnits = "2";
        _newIsActive = true;
        await LoadAsync();
    }

    private void StartEdit(Currency currency)
    {
        _actionProblem = null;
        _success = null;
        _editingCode = currency.Code;
        _editMinorUnits = currency.MinorUnits.ToString(CultureInfo.InvariantCulture);
        _editIsActive = currency.IsActive;
    }

    private void CancelEdit()
    {
        _editingCode = null;
        _actionProblem = null;
    }

    private async Task SaveEditAsync(Currency currency)
    {
        _actionProblem = null;
        _success = null;

        if (!int.TryParse(_editMinorUnits.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minorUnits)
            || minorUnits is < 0 or > 4)
        {
            _actionProblem = FieldProblem("minorUnits", UiText.T("Minor units are an integer between 0 and 4."));
            return;
        }

        _busy = true;

        var result = await Api.PatchAsync<Currency>(
            $"currencies/{currency.Code}",
            new
            {
                minorUnits,
                isActive = _editIsActive,
            },
            currency.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Currency {0} updated.", result.Value.Code);
        _editingCode = null;
        await LoadAsync();
    }

    private async Task DeactivateAsync(Currency currency)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Currency>(
            $"currencies/{currency.Code}/deactivate",
            new { },
            ifMatch: currency.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Currency {0} deactivated.", result.Value.Code);
        await LoadAsync();
    }

    private async Task ActivateAsync(Currency currency)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PatchAsync<Currency>(
            $"currencies/{currency.Code}",
            new { isActive = true },
            currency.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Currency {0} activated.", result.Value.Code);
        await LoadAsync();
    }

    private static string StatusClass(bool active) =>
        active
            ? "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-success-line bg-success-bg text-success"
            : "inline-flex items-center min-h-5 px-1.5 rounded border text-xs font-semibold whitespace-nowrap border-line bg-surface-2 text-muted";

    private static ApiProblem FieldProblem(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
