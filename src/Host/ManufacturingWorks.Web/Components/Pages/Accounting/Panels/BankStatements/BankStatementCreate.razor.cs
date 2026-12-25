using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels.BankStatements;

public partial class BankStatementCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Parameter] public IReadOnlyList<Account> Accounts { get; set; } = [];

    [Parameter] public EventCallback OnCreated { get; set; }

    private string _bankAccountCode = "";
    private string _bankOpening = "";
    private string _bankClosing = "";
    private List<BankLineDraft> _bankLines = [new()];

    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;

    private IEnumerable<Account> BankAccounts =>
        Accounts.Where(x => x.Active && string.Equals(x.ControlRole, "bank", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Code, StringComparer.Ordinal);

    private decimal LineMovement =>
        _bankLines.Sum(line =>
            AccountingInputs.TryPositiveMoney(line.Amount, Currency, out var amount)
                ? (line.Direction == "out" ? -amount : amount)
                : 0m);

    private decimal ExpectedClosing =>
        AccountingInputs.TrySignedAmount(_bankOpening, Currency, out var opening)
            ? opening + LineMovement
            : LineMovement;

    protected override void OnParametersSet()
    {
        if (EntityId is { } entityId && _loadedEntityId != entityId)
        {
            _loadedEntityId = entityId;
            _problem = null;
            _bankAccountCode = "";
            _bankOpening = "";
            _bankClosing = "";
            _bankLines = [new()];
        }

        var codes = BankAccounts.Select(x => x.Code).ToList();

        if (_bankAccountCode.Length == 0 || !codes.Contains(_bankAccountCode, StringComparer.Ordinal))
        {
            _bankAccountCode = codes.FirstOrDefault() ?? "";
        }
    }

    private string? LineInvalid(int index, string field) =>
        _problem?.Fields.ContainsKey($"lines.{index}.{field}") == true || _problem?.Fields.ContainsKey($"lines[{index}].{field}") == true
            ? "true"
            : null;

    private async Task ImportBankLinesAsync(InputFileChangeEventArgs args)
    {
        _problem = null;

        var file = args.File;

        if (file.Size > 1_000_000)
        {
            _problem = AccountingInputs.Missing("linesImport", UiText.T("The CSV file exceeds the 1 MB import limit."));
            return;
        }

        string text;

        await using (var stream = file.OpenReadStream(1_000_000))
        using (var reader = new StreamReader(stream))
        {
            text = await reader.ReadToEndAsync();
        }

        var rows = ParseCsvRows(text);
        var drafts = new List<BankLineDraft>();

        for (var index = 0; index < rows.Count; index++)
        {
            var cells = rows[index];

            if (cells.All(cell => string.IsNullOrWhiteSpace(cell)))
            {
                continue;
            }

            if (index == 0 && !DateOnly.TryParse(cells[0].Trim(), CultureInfo.InvariantCulture, out _))
            {
                continue;
            }

            if (cells.Length < 3)
            {
                _problem = AccountingInputs.Missing($"lines[{drafts.Count}].amount", UiText.T("Row {0} needs valueDate, direction, and amount.", index + 1));
                return;
            }

            var direction = cells[1].Trim().ToLowerInvariant() switch
            {
                "in" or "credit" or "cr" => "in",
                "out" or "debit" or "dr" => "out",
                var other => other
            };

            if (direction is not ("in" or "out"))
            {
                _problem = AccountingInputs.Missing($"lines[{drafts.Count}].direction", UiText.T("Row {0} direction must be in or out.", index + 1));
                return;
            }

            drafts.Add(new BankLineDraft
            {
                ValueDate = cells[0].Trim(),
                Direction = direction,
                Amount = cells[2].Trim(),
                Reference = cells.Length > 3 ? cells[3].Trim() : ""
            });
        }

        if (drafts.Count == 0)
        {
            _problem = AccountingInputs.Missing("linesImport", UiText.T("No bank lines were found in the CSV file."));
            return;
        }

        _bankLines = drafts;
    }

    private static List<string[]> ParseCsvRows(string text)
    {
        var rows = new List<string[]>();
        var cells = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;

        void EndField()
        {
            cells.Add(field.ToString());
            field.Clear();
        }

        void EndRow()
        {
            EndField();
            rows.Add(cells.ToArray());
            cells.Clear();
        }

        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];

            if (inQuotes)
            {
                if (current == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(current);
                }

                continue;
            }

            if (current == '"')
            {
                inQuotes = true;
            }
            else if (current == ',')
            {
                EndField();
            }
            else if (current == '\n')
            {
                EndRow();
            }
            else if (current != '\r')
            {
                field.Append(current);
            }
        }

        if (field.Length > 0 || cells.Count > 0)
        {
            EndRow();
        }

        return rows;
    }

    private void AddBankLine() => _bankLines.Add(new BankLineDraft());

    private void RemoveBankLine(BankLineDraft line)
    {
        if (_bankLines.Count > 1)
        {
            _bankLines.Remove(line);
        }
    }

    private async Task CreateBankStatementAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        var bankAccountCode = _bankAccountCode.Trim();

        if (bankAccountCode.Length == 0)
        {
            _problem = AccountingInputs.Missing("bankAccountCode", UiText.T("Choose a bank account."));
            return;
        }

        if (!AccountingInputs.TrySignedAmount(_bankOpening, Currency, out var opening))
        {
            _problem = AccountingInputs.Missing("openingBalance", UiText.T("Enter the opening balance."));
            return;
        }

        if (!AccountingInputs.TrySignedAmount(_bankClosing, Currency, out var closing))
        {
            _problem = AccountingInputs.Missing("closingBalance", UiText.T("Enter the closing balance."));
            return;
        }

        var currency = Currency;

        if (currency.Length != 3)
        {
            _problem = AccountingInputs.Missing("currency", UiText.T("The legal entity has no three-letter base currency."));
            return;
        }

        var prepared = new List<object>(_bankLines.Count);

        for (var index = 0; index < _bankLines.Count; index++)
        {
            var line = _bankLines[index];

            if (!DateOnly.TryParse(line.ValueDate, CultureInfo.InvariantCulture, out var valueDate))
            {
                _problem = AccountingInputs.Missing($"lines[{index}].valueDate", UiText.T("Enter the value date as yyyy-MM-dd."));
                return;
            }

            if (!AccountingInputs.TryPositiveMoney(line.Amount, Currency, out var amount))
            {
                _problem = AccountingInputs.Missing($"lines[{index}].amount", UiText.T("Enter a line amount greater than zero."));
                return;
            }

            prepared.Add(new
            {
                valueDate,
                direction = line.Direction,
                amount = new { amount = amount.ToString("0.0000", CultureInfo.InvariantCulture), currency },
                reference = AccountingInputs.NullIfEmpty(line.Reference)
            });
        }

        _busy = true;

        var result = await Api.PostAsync<BankStatement>(
            "bank-statements",
            new
            {
                legalEntityId = entityId,
                bankAccountCode,
                currency,
                openingBalance = new
                {
                    amount = opening.ToString("0.0000", CultureInfo.InvariantCulture),
                    currency
                },
                closingBalance = new
                {
                    amount = closing.ToString("0.0000", CultureInfo.InvariantCulture),
                    currency
                },
                lines = prepared
            });

        _busy = false;

        if (!result.Ok)
        {
            _problem = result.Problem;
            return;
        }

        _bankOpening = "";
        _bankClosing = "";
        _bankLines = [new()];
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "create-bank-statement");
        await OnCreated.InvokeAsync();
    }

    private sealed class BankLineDraft
    {
        public string ValueDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public string Direction { get; set; } = "in";

        public string Amount { get; set; } = "";

        public string Reference { get; set; } = "";
    }
}
