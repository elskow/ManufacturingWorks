using System.Globalization;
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

namespace ManufacturingWorks.Web.Components.Pages.MasterData;

public partial class Tax
{
    private bool _loading = true;
    private bool _busy;
    private bool _reportBusy;

    private Guid? _entityId;
    private IReadOnlyList<LegalEntity> _entities = [];
    private List<Account> _accounts = [];
    private List<TaxCode> _taxCodes = [];
    private TaxCode? _selectedTaxCode;
    private Guid? _editingTaxId;
    private string _editTaxRate = "";
    private string _editTaxKind = "output";
    private Guid? _editTaxAccountId;
    private bool _editTaxRecoverable;
    private bool _editTaxInclusive;
    private string _editTaxJurisdiction = "";
    private string _editTaxReportCode = "";

    private sealed record TaxCodeRow(string Label, IReadOnlyList<DistributionBar.Segment> Segments)
    {
        public decimal Total => Segments.Sum(segment => segment.Count);
    }

    private static readonly string[] RateTones = ["accent", "ok", "warn", "muted", "danger"];

    private IReadOnlyList<decimal> TaxCodeRates =>
        _taxCodes.Select(code => code.Rate).Distinct().OrderBy(rate => rate).ToArray();

    private IReadOnlyList<TaxCodeRow> TaxCodeMix
    {
        get
        {
            var rates = TaxCodeRates;
            var rows = new List<TaxCodeRow>();
            foreach (var direction in new[] { "output", "input", "withholding" })
            {
                var codes = _taxCodes.Where(code => code.Kind == direction).ToArray();
                if (codes.Length == 0)
                {
                    continue;
                }

                var segments = rates
                    .Select((rate, index) => new DistributionBar.Segment(
                        FormatPercent(rate),
                        codes.Count(code => code.Rate == rate),
                        RateTone(index)))
                    .ToArray();
                rows.Add(new TaxCodeRow(Display.Label(direction), segments));
            }

            return rows;
        }
    }

    private static string RateTone(int index) => RateTones[index % RateTones.Length];
    private TaxReport? _report;

    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _reportProblem;
    private string? _success;

    private string _newCode = "";
    private string _newRate = "";
    private string _newKind = "output";
    private Guid? _newAccountId;
    private bool _newRecoverable;
    private bool _newInclusive;
    private string _newJurisdiction = "";
    private string _newReportCode = "";

    private DateOnly _reportFrom = new(2026, 12, 1);
    private DateOnly _reportTo = new(2026, 12, 31);

    private bool _canManage => Session.HasPermission("accounting.subledger.manage");

    private string AccountRole => _newKind == "input" ? "tax_input" : "tax_output";

    private string EditAccountRole => _editTaxKind == "input" ? "tax_input" : "tax_output";

    private IEnumerable<Account> SelectableAccounts =>
        _accounts
            .Where(x => x.Active && (_newKind == "withholding" || x.ControlRole == AccountRole))
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Account> EditSelectableAccounts =>
        _accounts
            .Where(x => x.Active && (_editTaxKind == "withholding" || x.ControlRole == EditAccountRole))
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            _loading = false;
            return;
        }

        _entities = entities.Value;

        if (_entities.Count > 0)
        {
            _entityId = await Scope.ResolveAsync(_entities);
            Scope.Remember(_entityId);
            await LoadEntityAsync();
        }

        _loading = false;
    }

    private async Task EntityChangedAsync()
    {
        Scope.Remember(_entityId);
        _actionProblem = null;
        _reportProblem = null;
        _success = null;
        _report = null;
        _selectedTaxCode = null;
        await LoadEntityAsync();
    }

    private void OpenTaxCode(TaxCode taxCode) => _selectedTaxCode = taxCode;

    private void CloseTaxCode() => _selectedTaxCode = null;

    private async Task LoadEntityAsync()
    {
        if (_entityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var accounts = await Api.GetAllAsync<Account>($"accounts?legalEntityId={entityId}");

        if (!accounts.Ok || accounts.Value is null)
        {
            _pageProblem = accounts.Problem;
            return;
        }

        _accounts = accounts.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();

        await LoadTaxCodesAsync(entityId);
    }

    private async Task LoadTaxCodesAsync(Guid entityId)
    {
        var taxCodes = await Api.GetAllAsync<TaxCode>($"tax-codes?legalEntityId={entityId}");

        if (!taxCodes.Ok || taxCodes.Value is null)
        {
            _pageProblem = taxCodes.Problem;
            return;
        }

        _taxCodes = taxCodes.Value.OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
    }

    private void UppercaseCode() => _newCode = _newCode.Trim().ToUpperInvariant();

    private void KindChanged()
    {
        _newAccountId = null;

        if (_newKind == "withholding")
        {
            _newRecoverable = false;
            _newInclusive = false;
        }
    }

    private void EditKindChanged()
    {
        _editTaxAccountId = null;

        if (_editTaxKind == "withholding")
        {
            _editTaxRecoverable = false;
            _editTaxInclusive = false;
        }
    }

    private void StartEditTaxCode(TaxCode taxCode)
    {
        _actionProblem = null;
        _success = null;
        _selectedTaxCode = taxCode;
        _editingTaxId = taxCode.Id;
        _editTaxRate = (taxCode.Rate * 100m).ToString("0.####", CultureInfo.InvariantCulture);
        _editTaxKind = taxCode.Kind;
        _editTaxAccountId = taxCode.AccountId;
        _editTaxRecoverable = taxCode.Recoverable;
        _editTaxInclusive = taxCode.IsInclusive;
        _editTaxJurisdiction = taxCode.Jurisdiction;
        _editTaxReportCode = taxCode.ReportCode;
    }

    private void CancelEditTaxCode()
    {
        _editingTaxId = null;
        _actionProblem = null;
    }

    private async Task SaveTaxCodeAsync(TaxCode taxCode)
    {
        _actionProblem = null;
        _success = null;

        if (_entityId is not { } entityId)
        {
            _actionProblem = Missing("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        if (!decimal.TryParse(_editTaxRate.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent)
            || percent < 0 || percent > 100)
        {
            _actionProblem = Missing("rate", UiText.T("Enter a rate between 0 and 100."));
            return;
        }

        if (_editTaxKind == "withholding" && percent <= 0)
        {
            _actionProblem = Missing("rate", UiText.T("Enter a withholding rate greater than 0."));
            return;
        }

        if (_editTaxAccountId is not { } accountId || EditSelectableAccounts.All(x => x.Id != accountId))
        {
            _actionProblem = Missing("accountId", UiText.T("Choose an active account."));
            return;
        }

        var jurisdiction = string.IsNullOrWhiteSpace(_editTaxJurisdiction)
            ? taxCode.Jurisdiction
            : _editTaxJurisdiction.Trim().ToUpperInvariant();
        var reportCode = string.IsNullOrWhiteSpace(_editTaxReportCode)
            ? taxCode.ReportCode
            : _editTaxReportCode.Trim().ToUpperInvariant();

        _busy = true;
        var result = await UpdateTaxCodeAsync(taxCode, percent / 100m, _editTaxKind, accountId, _editTaxRecoverable, _editTaxInclusive, jurisdiction, reportCode, taxCode.Active);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _editingTaxId = null;
        _selectedTaxCode = result.Value;
        _success = UiText.T("Tax code {0} updated.", result.Value.Code);
        await LoadTaxCodesAsync(entityId);
    }

    private async Task ToggleTaxCodeActiveAsync(TaxCode taxCode)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;
        var result = await UpdateTaxCodeAsync(
            taxCode,
            taxCode.Rate,
            taxCode.Kind,
            null,
            taxCode.Recoverable,
            taxCode.IsInclusive,
            taxCode.Jurisdiction,
            taxCode.ReportCode,
            !taxCode.Active);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Value.Active
            ? UiText.T("Tax code {0} reactivated.", result.Value.Code)
            : UiText.T("Tax code {0} deactivated.", result.Value.Code);
        if (_selectedTaxCode?.Id == result.Value.Id)
        {
            _selectedTaxCode = result.Value;
        }

        if (_entityId is { } entityId)
        {
            await LoadTaxCodesAsync(entityId);
        }
    }

    private Task<ApiResponse<TaxCode>> UpdateTaxCodeAsync(
        TaxCode taxCode,
        decimal rate,
        string kind,
        Guid? accountId,
        bool recoverable,
        bool isInclusive,
        string jurisdiction,
        string reportCode,
        bool isActive) =>
        Api.PutAsync<TaxCode>(
            $"tax-codes/{taxCode.Id}",
            new
            {
                rate,
                kind,
                accountId,
                recoverable,
                isInclusive,
                isActive,
                jurisdiction,
                reportCode,
            },
            taxCode.Version);

    private async Task CreateTaxCodeAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_entityId is not { } entityId)
        {
            _actionProblem = Missing("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        var code = _newCode.Trim().ToUpperInvariant();

        if (code.Length == 0 || code.Length > 32)
        {
            _actionProblem = Missing("code", UiText.T("Enter a code of at most 32 characters."));
            return;
        }

        if (!decimal.TryParse(_newRate.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) ||
            percent < 0 || percent > 100)
        {
            _actionProblem = Missing("rate", UiText.T("Enter a rate between 0 and 100."));
            return;
        }

        if (_newKind == "withholding" && percent <= 0)
        {
            _actionProblem = Missing("rate", UiText.T("Enter a withholding rate greater than 0."));
            return;
        }

        if (_newAccountId is not { } accountId || SelectableAccounts.All(x => x.Id != accountId))
        {
            _actionProblem = Missing("accountId", UiText.T("Choose an active account."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<TaxCode>(
            "tax-codes",
            new
            {
                legalEntityId = entityId,
                code,
                rate = percent / 100m,
                kind = _newKind,
                accountId,
                recoverable = _newKind == "withholding" ? false : _newRecoverable,
                isInclusive = _newKind == "withholding" ? false : _newInclusive,
                jurisdiction = string.IsNullOrWhiteSpace(_newJurisdiction) ? null : _newJurisdiction.Trim().ToUpperInvariant(),
                reportCode = string.IsNullOrWhiteSpace(_newReportCode) ? null : _newReportCode.Trim().ToUpperInvariant(),
            });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Tax code {0} created at {1}.", result.Value.Code, FormatPercent(result.Value.Rate));
        _newCode = "";
        _newRate = "";
        _newAccountId = null;
        _newRecoverable = false;
        _newInclusive = false;
        _newJurisdiction = "";
        _newReportCode = "";
        await LoadTaxCodesAsync(entityId);
    }

    private async Task RunReportAsync()
    {
        _reportProblem = null;

        if (_entityId is not { } entityId)
        {
            _reportProblem = Missing("legalEntityId", UiText.T("Choose a legal entity."));
            return;
        }

        if (_reportTo < _reportFrom)
        {
            _reportProblem = Missing("periodTo", UiText.T("The end date must be on or after the start date."));
            return;
        }

        _reportBusy = true;

        var result = await Api.GetAsync<TaxReport>(
            $"tax-reports?legalEntityId={entityId}&periodFrom={_reportFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&periodTo={_reportTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");

        _reportBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _report = null;
            _reportProblem = result.Problem;
            return;
        }

        _report = result.Value;
    }

    private string AccountCode(Guid? accountId) =>
        accountId is { } id ? _accounts.FirstOrDefault(x => x.Id == id)?.Code ?? UiText.T("None") : UiText.T("None");

    private static string FormatPercent(decimal rate) =>
        (rate * 100m).ToString("0.####", CultureInfo.InvariantCulture) + "%";

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
