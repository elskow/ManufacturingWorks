using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.Overview;

public partial class AccountingOverview
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    private List<Account> _accounts = [];
    private List<FiscalPeriod> _periods = [];
    private List<JournalEntry> _journals = [];
    private List<CustomerInvoice> _customerInvoices = [];
    private List<SupplierInvoice> _supplierInvoices = [];
    private List<BankStatement> _bankStatements = [];
    private List<JournalEntry> _recentJournals = [];
    private bool _loading = true;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;
    private int _loadVersion;

    private FiscalPeriod? OpenPeriod =>
        _periods.FirstOrDefault(period => period.Status == "open")
        ?? _periods.OrderByDescending(period => period.PeriodMonth, StringComparer.Ordinal).FirstOrDefault();

    private List<JournalEntry> DraftJournals =>
        _journals.Where(entry => entry.Status == "draft").ToList();

    private int OpenStatementsCount =>
        _bankStatements.Count(statement => statement.Status == "open");

    private int UnmatchedStatementLines =>
        _bankStatements.Where(statement => statement.Status == "open").Sum(statement => statement.UnmatchedLineCount);

    private decimal ReceivableTotal =>
        _customerInvoices
            .Where(invoice => invoice.Status != "paid" && invoice.OutstandingAmount.AmountValue > 0)
            .Sum(invoice => invoice.OutstandingAmount.AmountValue);

    private decimal PayableTotal =>
        _supplierInvoices
            .Where(invoice => invoice.Status is "posted" or "partially_paid" && invoice.OutstandingAmount.AmountValue > 0)
            .Sum(invoice => invoice.OutstandingAmount.AmountValue);

    private IReadOnlyList<AgingBucket> ReceivableAging =>
        BuildAging(
            _customerInvoices
                .Where(invoice => invoice.OutstandingAmount.AmountValue > 0)
                .Select(invoice => (invoice.DueDate, invoice.OutstandingAmount.AmountValue)));

    private IReadOnlyList<AgingBucket> PayableAging =>
        BuildAging(
            _supplierInvoices
                .Where(invoice => invoice.Status is "posted" or "partially_paid" && invoice.OutstandingAmount.AmountValue > 0)
                .Select(invoice => (invoice.DueDate, invoice.OutstandingAmount.AmountValue)));

    private string SectionHref(string section) =>
        EntityId is { } entityId
            ? $"/accounting/{section}?entity={entityId}"
            : $"/accounting/{section}";

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId || _loadedEntityId == entityId)
        {
            return;
        }

        _loadedEntityId = entityId;
        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _loading = true;
        _problem = null;

        var accountsTask = Api.GetAllAsync<Account>($"accounts?legalEntityId={entityId}");
        var periodsTask = Api.GetAllAsync<FiscalPeriod>($"fiscal-periods?legalEntityId={entityId}");
        var journalsTask = Api.GetAllAsync<JournalEntry>($"journal-entries?legalEntityId={entityId}");
        var customerInvoicesTask = Api.GetAllAsync<CustomerInvoice>($"customer-invoices?legalEntityId={entityId}");
        var supplierInvoicesTask = Api.GetAllAsync<SupplierInvoice>($"supplier-invoices?legalEntityId={entityId}");
        var bankStatementsTask = Api.GetAllAsync<BankStatement>($"bank-statements?legalEntityId={entityId}");

        await Task.WhenAll(
            accountsTask,
            periodsTask,
            journalsTask,
            customerInvoicesTask,
            supplierInvoicesTask,
            bankStatementsTask);

        if (version != _loadVersion) return;
        if (!TrySet(await accountsTask, value => _accounts = value)) return;
        if (!TrySet(await periodsTask, value => _periods = value)) return;
        if (!TrySet(await journalsTask, value => _journals = value)) return;
        if (!TrySet(await customerInvoicesTask, value => _customerInvoices = value)) return;
        if (!TrySet(await supplierInvoicesTask, value => _supplierInvoices = value)) return;
        if (!TrySet(await bankStatementsTask, value => _bankStatements = value)) return;

        _recentJournals = _journals
            .OrderByDescending(entry => entry.EntryDate)
            .ThenByDescending(entry => entry.DocumentNumber, StringComparer.Ordinal)
            .Take(5)
            .ToList();
        _loading = false;
    }

    private bool TrySet<T>(ApiResponse<List<T>> response, Action<List<T>> assign)
    {
        if (!response.Ok || response.Value is null)
        {
            _problem = response.Problem;
            _loading = false;
            return false;
        }

        assign(response.Value);
        return true;
    }

    private static IReadOnlyList<AgingBucket> BuildAging(IEnumerable<(DateOnly DueDate, decimal Amount)> items)
    {
        var buckets = new decimal[5];
        var counts = new int[5];
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        foreach (var (dueDate, amount) in items)
        {
            var days = today.DayNumber - dueDate.DayNumber;
            var index = days <= 0 ? 0 : days <= 30 ? 1 : days <= 60 ? 2 : days <= 90 ? 3 : 4;
            buckets[index] += amount;
            counts[index]++;
        }

        string[] labels =
        [
            UiText.T("Current"),
            UiText.T("1–30 days"),
            UiText.T("31–60 days"),
            UiText.T("61–90 days"),
            UiText.T("90+ days")
        ];
        return labels.Select((label, index) => new AgingBucket(label, counts[index], buckets[index])).ToList();
    }

    private sealed record AgingBucket(string Label, int Count, decimal Amount);
}
