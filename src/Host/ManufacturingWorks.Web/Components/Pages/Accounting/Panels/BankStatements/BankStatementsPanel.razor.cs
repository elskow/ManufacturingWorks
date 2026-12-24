using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.BankStatements;

public partial class BankStatementsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? PreselectDocument { get; set; }

    private List<BankStatement> _bankStatements = [];
    private List<Account> _accounts = [];
    private List<CustomerReceipt> _customerReceipts = [];
    private List<SupplierPayment> _supplierPayments = [];
    private readonly Dictionary<Guid, string> _explicitChoices = [];
    private BankStatement? _selectedStatement;
    private string _filter = "";
    private string? _statusFilter;
    private bool _busy;
    private bool _exporting;
    private bool _preselectApplied;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadVersion;
    private bool _wasActive;

    private bool _canSubledgerManage => Session.HasPermission("accounting.subledger.manage");

    private IReadOnlyList<(string Status, int Count)> StatementStatusGroups =>
        _bankStatements
            .GroupBy(statement => statement.Status, StringComparer.Ordinal)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .OrderBy(item => Display.StatusRank(item.Status))
            .ThenBy(item => Display.Label(item.Status), StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<BankStatement> FilteredStatements
    {
        get
        {
            var token = _filter.Trim();

            return _bankStatements
                .Where(statement => _statusFilter is null || statement.Status == _statusFilter)
                .Where(statement => token.Length == 0
                    || statement.BankAccountCode.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || statement.Currency.Contains(token, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        var entityChanged = _loadedEntityId != entityId;

        if (!entityChanged && !(Active && !_wasActive))
        {
            _wasActive = Active;
            return;
        }

        _wasActive = Active;

        if (entityChanged)
        {
            _loadedEntityId = entityId;
            _actionProblem = null;
            _success = null;
            _bankStatements = [];
            _selectedStatement = null;
            _statusFilter = null;
            _filter = "";
            _preselectApplied = false;
        }

        await LoadAsync(entityId);
    }

    private async Task LoadAsync(Guid entityId)
    {
        var version = ++_loadVersion;
        _pageProblem = null;

        var statements = await Api.GetAllAsync<BankStatement>($"bank-statements?legalEntityId={entityId}");

        if (version != _loadVersion)
        {
            return;
        }

        if (!statements.Ok || statements.Value is null)
        {
            _pageProblem = statements.Problem;
            return;
        }

        _bankStatements = statements.Value
            .OrderByDescending(x => x.Lines.Count == 0 ? DateOnly.MinValue : x.Lines.Max(line => line.ValueDate))
            .ThenByDescending(x => x.Id)
            .ToList();

        if (_canSubledgerManage)
        {
            var accounts = await Api.GetAllAsync<Account>($"accounts?legalEntityId={entityId}");

            if (version != _loadVersion)
            {
                return;
            }

            if (!accounts.Ok || accounts.Value is null)
            {
                _actionProblem = accounts.Problem;
                return;
            }

            _accounts = accounts.Value;

            var receipts = await Api.GetAllAsync<CustomerReceipt>($"customer-receipts?legalEntityId={entityId}");

            if (version != _loadVersion)
            {
                return;
            }

            if (!receipts.Ok || receipts.Value is null)
            {
                _actionProblem = receipts.Problem;
                return;
            }

            var payments = await Api.GetAllAsync<SupplierPayment>($"supplier-payments?legalEntityId={entityId}");

            if (version != _loadVersion)
            {
                return;
            }

            if (!payments.Ok || payments.Value is null)
            {
                _actionProblem = payments.Problem;
                return;
            }

            _customerReceipts = receipts.Value;
            _supplierPayments = payments.Value;
        }

        ApplyPreselect();
    }

    private void ApplyPreselect()
    {
        if (_preselectApplied || PreselectDocument is not { } preselect)
        {
            return;
        }

        _preselectApplied = true;
        _selectedStatement = _bankStatements.FirstOrDefault(statement => statement.Id == preselect);
    }

    private async Task ExportStatementsAsync()
    {
        if (_exporting)
        {
            return;
        }

        _exporting = true;
        try
        {
            var headers = new[] { UiText.T("Bank account"), UiText.T("Currency"), UiText.T("Period"), UiText.T("Status"), UiText.T("Opening balance"), UiText.T("Matched line total"), UiText.T("Difference"), UiText.T("Closing balance"), UiText.T("Unmatched lines"), UiText.T("Total lines") };
            var rows = FilteredStatements
                .Select(statement => (IReadOnlyList<string>)new[]
                {
                    statement.BankAccountCode,
                    statement.Currency,
                    StatementPeriod(statement),
                    Display.Label(statement.Status),
                    Display.Money(statement.OpeningBalance),
                    Display.Money(statement.MatchedTotal),
                    Display.Money(statement.Difference),
                    Display.Money(statement.ClosingBalance),
                    statement.UnmatchedLineCount.ToString(CultureInfo.InvariantCulture),
                    statement.Lines.Count.ToString(CultureInfo.InvariantCulture),
                })
                .ToList();
            await CsvExport.DownloadAsync(JS, "bank-statements", headers, rows);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task StatusFilterChanged(string? status)
    {
        _statusFilter = status;
        await Task.CompletedTask;
    }

    private static string StatementPeriod(BankStatement statement) =>
        statement.Lines.Count == 0
            ? UiText.T("No lines")
            : $"{statement.Lines.Min(line => line.ValueDate):yyyy-MM-dd} – {statement.Lines.Max(line => line.ValueDate):yyyy-MM-dd}";

    private static string UnmatchedCloseNote(BankStatement statement) =>
        statement.UnmatchedLineCount == 0
            ? UiText.T("All lines are matched.")
            : UiText.T(statement.UnmatchedLineCount == 1 ? "{0} unmatched line will remain listed after closing." : "{0} unmatched lines will remain listed after closing.", statement.UnmatchedLineCount);

    private void OpenStatement(BankStatement statement) => _selectedStatement = statement;

    private void CloseStatement() => _selectedStatement = null;

    private static string? MatchedDocumentHref(BankStatement statement, BankStatementLine line)
    {
        if (line.MatchedDocumentId is not { } id)
        {
            return null;
        }

        return line.MatchedDocumentType switch
        {
            "customer_receipt" => $"/accounting/customer-receipts?entity={statement.LegalEntityId}&document={id}",
            "supplier_payment" => $"/accounting/supplier-payments?entity={statement.LegalEntityId}&document={id}",
            "customer_invoice" => $"/accounting/customer-invoices?entity={statement.LegalEntityId}&document={id}",
            "supplier_invoice" => $"/accounting/supplier-invoices?entity={statement.LegalEntityId}&document={id}",
            "journal_entry" => $"/accounting/journals?entity={statement.LegalEntityId}&journal={id}",
            _ => null,
        };
    }

    private static string MatchedDocumentLabel(BankStatementLine line) =>
        line.MatchedDocumentType switch
        {
            "customer_receipt" => UiText.T("Customer receipt"),
            "supplier_payment" => UiText.T("Supplier payment"),
            "customer_invoice" => UiText.T("Customer invoice"),
            "supplier_invoice" => UiText.T("Supplier invoice"),
            "journal_entry" => UiText.T("Journal entry"),
            null or "" => UiText.T("Matched document"),
            var other => Display.Label(other),
        };

    private sealed record MatchCandidate(string Type, Guid Id, string Label);

    private List<MatchCandidate> MatchCandidates(BankStatement statement, BankStatementLine line)
    {
        var matchedIds = _bankStatements
            .SelectMany(x => x.Lines)
            .Where(x => x.MatchedDocumentId is not null)
            .Select(x => x.MatchedDocumentId!.Value)
            .ToHashSet();

        if (line.Direction == "in")
        {
            return _customerReceipts
                .Where(receipt => receipt.Status == "posted"
                    && receipt.LegalEntityId == statement.LegalEntityId
                    && receipt.BankAccountCode == statement.BankAccountCode
                    && receipt.Currency == statement.Currency
                    && receipt.ReceivedAmount.AmountValue == line.Amount.AmountValue
                    && !matchedIds.Contains(receipt.Id))
                .OrderBy(receipt => receipt.ValueDate)
                .ThenBy(receipt => receipt.Id)
                .Select(receipt => new MatchCandidate("customer_receipt", receipt.Id, $"{receipt.DocumentNumber} · {Display.Money(receipt.ReceivedAmount)}"))
                .ToList();
        }

        return _supplierPayments
            .Where(payment => payment.Status == "posted"
                && payment.LegalEntityId == statement.LegalEntityId
                && payment.BankAccountCode == statement.BankAccountCode
                && payment.Currency == statement.Currency
                && payment.PaidAmount.AmountValue == line.Amount.AmountValue
                && !matchedIds.Contains(payment.Id))
            .OrderBy(payment => payment.PaymentDate)
            .ThenBy(payment => payment.Id)
            .Select(payment => new MatchCandidate("supplier_payment", payment.Id, $"{payment.DocumentNumber} · {Display.Money(payment.PaidAmount)}"))
            .ToList();
    }

    private string ChoiceFor(Guid lineId) => _explicitChoices.GetValueOrDefault(lineId, "");

    private void SetChoice(Guid lineId, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            _explicitChoices.Remove(lineId);
        }
        else
        {
            _explicitChoices[lineId] = value;
        }
    }

    private async Task ExplicitMatchAsync(BankStatement statement, BankStatementLine line)
    {
        var choice = ChoiceFor(line.Id);
        var separator = choice.IndexOf(':');

        if (separator <= 0 || !Guid.TryParse(choice.AsSpan(separator + 1), out var documentId))
        {
            return;
        }

        var documentType = choice[..separator];
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<BankStatement>(
            $"bank-statements/{statement.Id}/match",
            new
            {
                matches = new[]
                {
                    new
                    {
                        lineId = line.Id,
                        documentType,
                        documentId,
                    },
                },
            },
            ifMatch: statement.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _explicitChoices.Remove(line.Id);
        _success = UiText.T("Line matched explicitly.");
        await LoadAsync(statement.LegalEntityId);
        _selectedStatement = _bankStatements.FirstOrDefault(x => x.Id == statement.Id);
    }

    private async Task MatchBankStatementAsync(BankStatement statement)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<BankStatement>(
            $"bank-statements/{statement.Id}/match",
            new { },
            ifMatch: statement.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Value.UnmatchedLineCount == 0
            ? UiText.T("Bank statement matched. All lines are reconciled.")
            : UiText.T("Bank statement matched. {0} line(s) remain unmatched.", result.Value.UnmatchedLineCount);

        await LoadAsync(statement.LegalEntityId);
        _selectedStatement = _bankStatements.FirstOrDefault(x => x.Id == statement.Id);
    }

    private async Task CloseBankStatementAsync(BankStatement statement)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<BankStatement>(
            $"bank-statements/{statement.Id}/close",
            new { },
            ifMatch: statement.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Value.UnmatchedLineCount == 0
            ? UiText.T("Bank statement closed.")
            : UiText.T("Bank statement closed with {0} unmatched line(s) listed for follow-up.", result.Value.UnmatchedLineCount);
        await LoadAsync(statement.LegalEntityId);
        _selectedStatement = _bankStatements.FirstOrDefault(x => x.Id == statement.Id);
    }

    private async Task BankStatementCreatedAsync()
    {
        _success = UiText.T("Bank statement recorded.");

        if (EntityId is { } entityId)
        {
            await LoadAsync(entityId);
        }
    }
}
