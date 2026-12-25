using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.Periods;

public partial class PeriodsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string EntityLabel { get; set; } = "";

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    private List<FiscalPeriod> _periods = [];
    private bool _busy;
    private bool _exporting;
    private string _filter = "";
    private string? _statusFilter;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _formProblem;
    private string? _success;
    private FiscalPeriod? _reopenPeriod;
    private string _reopenReason = "";
    private ApiProblem? _reopenProblem;

    private string _newPeriodMonth = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private CloseChecklist? _checklist;
    private CloseChecklist? _openChecklist;
    private Guid? _checklistPeriodId;
    private bool _loadingChecklist;
    private ApiProblem? _checklistProblem;

    private Guid? _loadedEntityId;
    private int _loadVersion;

    private bool CanClosePeriod => Session.HasPermission("accounting.period.close");
    private bool CanReopenPeriod => Session.HasPermission("accounting.period.reopen");

    private IReadOnlyList<(string Status, int Count)> PeriodStatusGroups =>
        _periods
            .GroupBy(period => period.Status, StringComparer.Ordinal)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .OrderBy(item => Display.StatusRank(item.Status))
            .ThenBy(item => AccountingInputs.StatusLabel(item.Status), StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<FiscalPeriod> FilteredPeriods
    {
        get
        {
            var token = _filter.Trim();

            return _periods
                .Where(period => _statusFilter is null || period.Status == _statusFilter)
                .Where(period => token.Length == 0
                    || period.PeriodMonth.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || AccountingInputs.StatusLabel(period.Status).Contains(token, StringComparison.OrdinalIgnoreCase)
                    || ShortId(period.ClosedBy).Contains(token, StringComparison.OrdinalIgnoreCase))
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
        _statusFilter = null;
        _checklist = null;
        _openChecklist = null;
        _checklistPeriodId = null;
        _checklistProblem = null;
        _loadingChecklist = false;
        _reopenPeriod = null;
        _reopenReason = "";
        _reopenProblem = null;
        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _pageProblem = null;

        var periods = await Api.GetAllAsync<FiscalPeriod>($"fiscal-periods?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!periods.Ok || periods.Value is null)
        {
            _pageProblem = periods.Problem;
            return;
        }

        _periods = periods.Value.OrderByDescending(x => x.PeriodMonth, StringComparer.Ordinal).ToList();

        var open = _periods.FirstOrDefault(x => x.Status == "open");
        if (open is not null)
        {
            await LoadChecklistAsync(open);
        }
        else
        {
            _checklist = null;
            _openChecklist = null;
            _checklistPeriodId = null;
            _checklistProblem = null;
        }
    }

    private async Task LoadChecklistAsync(FiscalPeriod period)
    {
        _loadingChecklist = true;
        _checklistProblem = null;

        try
        {
            var result = await Api.GetAsync<CloseChecklist>($"fiscal-periods/{period.Id}/close-checklist");
            if (!result.Ok || result.Value is null)
            {
                _checklistProblem = result.Problem;
                return;
            }

            _checklist = result.Value;
            _checklistPeriodId = period.Id;

            if (result.Value.Status == "open")
            {
                _openChecklist = result.Value;
            }
        }
        finally
        {
            _loadingChecklist = false;
        }
    }

    private async Task OpenChecklistAsync(FiscalPeriod period)
    {
        _actionProblem = null;
        await LoadChecklistAsync(period);
    }

    private async Task RefreshChecklistAsync()
    {
        if (_checklistPeriodId is not { } periodId)
        {
            return;
        }

        var period = _periods.FirstOrDefault(x => x.Id == periodId);
        if (period is not null)
        {
            await LoadChecklistAsync(period);
        }
    }

    private async Task CloseChecklistPeriodAsync()
    {
        if (_checklist is null)
        {
            return;
        }

        var period = _periods.FirstOrDefault(x => x.Id == _checklist.FiscalPeriodId);
        if (period is not null)
        {
            await ClosePeriodAsync(period);
        }
    }

    private async Task CreatePeriodAsync()
    {
        _formProblem = null;
        _actionProblem = null;
        _success = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_newPeriodMonth.Length != 7 || _newPeriodMonth[4] != '-')
        {
            _formProblem = AccountingInputs.Missing("periodMonth", UiText.T("Enter the period month as yyyy-MM."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<FiscalPeriod>(
            "fiscal-periods",
            new { legalEntityId = entityId, periodMonth = _newPeriodMonth },
            idempotencyKey: AccountingInputs.NewKey("fiscal_period_open"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _formProblem = result.Problem;
            return;
        }

        _success = UiText.T("Fiscal period {0} opened.", result.Value.PeriodMonth);
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "create-period");
        await LoadAsync(entityId);
    }

    private async Task StatusFilterChanged(string? status)
    {
        _statusFilter = status;
        await Task.CompletedTask;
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
                UiText.T("Period"),
                UiText.T("Status"),
                UiText.T("Closed by"),
                UiText.T("Closed at")
            };
            var rows = FilteredPeriods
                .Select(period => (IReadOnlyList<string>)new[]
                {
                    period.PeriodMonth,
                    AccountingInputs.StatusLabel(period.Status),
                    period.ClosedBy?.ToString() ?? "",
                    period.ClosedAt?.ToString("O", CultureInfo.InvariantCulture) ?? ""
                })
                .ToList();
            await CsvExport.DownloadAsync(Js, "fiscal-periods", headers, rows);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task ClosePeriodAsync(FiscalPeriod period)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<FiscalPeriod>(
            $"fiscal-periods/{period.Id}/close",
            idempotencyKey: AccountingInputs.NewKey("fiscal_period_close"),
            ifMatch: period.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            await LoadChecklistAsync(period);
            return;
        }

        _success = UiText.T("Fiscal period {0} closed.", result.Value.PeriodMonth);
        await LoadAsync(period.LegalEntityId);
    }

    private async Task OpenReopenAsync(FiscalPeriod period)
    {
        _actionProblem = null;
        _reopenPeriod = period;
        _reopenReason = "";
        _reopenProblem = null;
        await Js.InvokeVoidAsync("mwShell.openCreatePanel", "reopen-period");
    }

    private async Task CancelReopenAsync()
    {
        _reopenPeriod = null;
        _reopenReason = "";
        _reopenProblem = null;
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "reopen-period");
    }

    private async Task ReopenPeriodAsync()
    {
        _reopenProblem = null;

        if (_reopenPeriod is not { } period)
        {
            return;
        }

        var reason = _reopenReason.Trim();

        if (reason.Length is < 1 or > 512)
        {
            _reopenProblem = AccountingInputs.Missing("reason", UiText.T("Enter a reason of 1 to 512 characters."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<FiscalPeriod>(
            $"fiscal-periods/{period.Id}/reopen",
            new { reason },
            idempotencyKey: AccountingInputs.NewKey("fiscal_period_reopen"),
            ifMatch: period.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _reopenProblem = result.Problem;
            return;
        }

        _success = UiText.T("Fiscal period {0} reopened.", result.Value.PeriodMonth);
        _reopenPeriod = null;
        _reopenReason = "";
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "reopen-period");
        await LoadAsync(period.LegalEntityId);
    }

    private string ClosePrompt(FiscalPeriod period)
    {
        var checklist = _checklist is { } current && current.FiscalPeriodId == period.Id
            ? current
            : _openChecklist is { } open && open.FiscalPeriodId == period.Id
                ? open
                : null;

        return checklist is null
            ? UiText.T("Close fiscal period {0}? The close checklist must pass; {0} accepts no new postings afterwards and the close records your user and UTC timestamp.", period.PeriodMonth)
            : ChecklistClosePrompt(checklist);
    }

    private static string ChecklistClosePrompt(CloseChecklist checklist)
    {
        var blockers = checklist.Checks
            .Where(check => check.Blocking && check.Status != "clear")
            .Select(check => UiText.T("{0} ({1})", LocalizeText(check.Label), LocalizeText(check.Owner)))
            .ToList();

        return blockers.Count == 0
            ? UiText.T("Close fiscal period {0}? After closing, {0} accepts no new postings and the close records your user and UTC timestamp.", checklist.PeriodMonth)
            : UiText.T("Close fiscal period {0}? Blocking checks remain: {1}. The close will be rejected until they are resolved. After closing, {0} accepts no new postings and the close records your user and UTC timestamp.", checklist.PeriodMonth, string.Join("; ", blockers));
    }

    private static string ChecklistStatusClass(string status) => status switch
    {
        "clear" or "reconciled" => Display.BadgeClass("reconciled"),
        "blocked" or "mismatch" or "control_account_missing" => Display.BadgeClass("blocked"),
        "attention" => Display.BadgeClass("pending"),
        _ => Display.BadgeClass(status)
    };

    private static string ShortId(Guid? id) => AccountingInputs.ShortId(id);

    private static string LocalizeText(string value) => UiText.Resolve(value) ?? value;

    private static string CloseCheckDetail(CloseCheckItem check)
    {
        if (check.Detail.StartsWith("No active control account is configured for this role.", StringComparison.Ordinal))
        {
            return UiText.T("No active control account is configured for this role.");
        }

        if (check.Key.EndsWith("_control_reconciliation", StringComparison.Ordinal))
        {
            var values = DetailNumbers(check.Detail);

            if (check.Key == "gr_ir_control_reconciliation" && values.Count >= 6)
            {
                return UiText.T(
                    "Open receipt value {0}, posted supplier invoice clearing {1}, purchase return clearing {2}; open GR/IR {3}, control {4}, difference {5}.",
                    DetailAmount(values[0]),
                    DetailAmount(values[1]),
                    DetailAmount(values[2]),
                    DetailAmount(values[3]),
                    DetailAmount(values[4]),
                    DetailAmount(values[5]));
            }

            if (values.Count >= 2 && check.Detail.Contains(" equals ", StringComparison.Ordinal))
            {
                return UiText.T("Control {0} equals subledger {1}.", DetailAmount(values[0]), DetailAmount(values[1]));
            }

            if (values.Count >= 4)
            {
                return UiText.T(
                    "Control {0}, subledger {1}, difference {2} across {3} line(s).",
                    DetailAmount(values[0]),
                    DetailAmount(values[1]),
                    DetailAmount(values[2]),
                    values[3].ToString("0", CultureInfo.CurrentCulture));
            }
        }

        return check.Key switch
        {
            "draft_journals" => check.BlockerCount == 0
                ? UiText.T("No draft journals remain in the period.")
                : UiText.T("{0} draft journal(s) remain in the period.", check.BlockerCount),
            "unposted_posting_requests" => check.BlockerCount == 0
                ? UiText.T("No stock posting is waiting for accounting.")
                : UiText.T("{0} stock posting(s) are waiting for accounting.", check.BlockerCount),
            "bank_reconciliation" => check.BlockerCount == 0
                ? UiText.T("No open bank statements remain for the legal entity.")
                : UiText.T("{0} bank statement(s) remain open.", check.BlockerCount),
            _ => LocalizeText(check.Detail)
        };
    }

    private static List<decimal> DetailNumbers(string detail) =>
        System.Text.RegularExpressions.Regex.Matches(detail, @"-?\d+(?:\.\d+)?")
            .Select(match => decimal.Parse(match.Value, NumberStyles.Number, CultureInfo.InvariantCulture))
            .ToList();

    private static string DetailAmount(decimal value) => value.ToString("#,##0.0000", CultureInfo.CurrentCulture);
}
