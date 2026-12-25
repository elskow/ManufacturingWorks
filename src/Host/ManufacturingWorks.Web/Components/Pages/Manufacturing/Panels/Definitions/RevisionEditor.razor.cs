using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Definitions;

public partial class RevisionEditor
{
    [Parameter, EditorRequired] public ProductionDefinition Definition { get; set; } = null!;

    [Parameter] public ProductionDefinitionRevision? Source { get; set; }

    [Parameter] public bool Editing { get; set; }

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<WorkCenter> WorkCenters { get; set; } = [];

    [Parameter] public EventCallback OnCancel { get; set; }

    [Parameter] public EventCallback<Guid> OnSaved { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    private sealed class LineDraft
    {
        public string LineType { get; set; } = "input";
        public Guid? ItemId { get; set; }
        public string Quantity { get; set; } = "1.000000";
        public string ScrapFactor { get; set; } = "0";
        public string IssuePolicy { get; set; } = "manual";
        public string YieldPercentage { get; set; } = "100.0000";
        public string OutputType { get; set; } = "main";
        public string AllocationPercentage { get; set; } = "";
    }

    private sealed class OperationDraft
    {
        public string Sequence { get; set; } = "10";
        public Guid? WorkCenterId { get; set; }
        public string SetupMinutes { get; set; } = "0";
        public string RunMinutes { get; set; } = "1.0000";
        public string Instructions { get; set; } = "";
    }

    private readonly string _revisionCodeId = $"revision-code-{Guid.NewGuid():N}";
    private readonly string _effectiveFromId = $"revision-from-{Guid.NewGuid():N}";
    private readonly string _effectiveToId = $"revision-to-{Guid.NewGuid():N}";

    private ApiProblem? _problem;
    private bool _busy;
    private bool _prepared;
    private string _revisionCode = "";
    private string _effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _effectiveTo = "";
    private List<LineDraft> _lines = [];
    private List<OperationDraft> _operations = [];

    private bool IsProcess => string.Equals(Definition.ProductionModel, "process", StringComparison.Ordinal);

    protected override void OnParametersSet()
    {
        if (_prepared)
        {
            return;
        }

        _prepared = true;
        _revisionCode = Editing ? Source?.RevisionCode ?? "" : SuggestCode(Source?.RevisionCode);
        _effectiveFrom = Editing && Source is not null
            ? Source.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _effectiveTo = Editing && Source?.EffectiveTo is { } effectiveTo
            ? effectiveTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "";

        if (Source is not null && Source.Lines.Count > 0)
        {
            _lines = Source.Lines.Select(ToDraft).ToList();
        }
        else
        {
            _lines = [new LineDraft()];

            if (IsProcess)
            {
                _lines.Add(new LineDraft
                {
                    LineType = "output",
                    ItemId = Definition.ItemId,
                    YieldPercentage = "100.0000",
                    OutputType = "main",
                    AllocationPercentage = "100.000000"
                });
            }
        }

        if (Source is not null && Source.Operations.Count > 0)
        {
            _operations = Source.Operations.Select(operation => new OperationDraft
            {
                Sequence = operation.Sequence.ToString(CultureInfo.InvariantCulture),
                WorkCenterId = operation.WorkCenterId,
                SetupMinutes = operation.SetupMinutes.ToString(CultureInfo.InvariantCulture),
                RunMinutes = operation.RunTimeMinutesPerUnit,
                Instructions = operation.Instructions ?? ""
            }).ToList();
        }
        else
        {
            _operations = [new OperationDraft()];
        }
    }

    private static LineDraft ToDraft(ProductionDefinitionLine line) => new()
    {
        LineType = line.LineType,
        ItemId = line.ItemId,
        Quantity = line.Quantity.Amount.ToString("0.######", CultureInfo.InvariantCulture),
        ScrapFactor = line.ScrapFactor,
        IssuePolicy = string.IsNullOrWhiteSpace(line.IssuePolicy) ? "manual" : line.IssuePolicy,
        YieldPercentage = string.IsNullOrWhiteSpace(line.PlannedYieldPercentage) ? "100.0000" : line.PlannedYieldPercentage,
        OutputType = string.IsNullOrWhiteSpace(line.OutputType) ? "main" : line.OutputType,
        AllocationPercentage = line.AllocationPercentage ?? ""
    };

    private static string SuggestCode(string? current)
    {
        if (string.IsNullOrWhiteSpace(current))
        {
            return "A";
        }

        var trimmed = current.Trim();
        var prefixLength = trimmed.Length;

        while (prefixLength > 0 && char.IsDigit(trimmed[prefixLength - 1]))
        {
            prefixLength--;
        }

        if (prefixLength == trimmed.Length)
        {
            return $"{trimmed}-2";
        }

        if (prefixLength == 0 && int.TryParse(trimmed, out var number))
        {
            return (number + 1).ToString(CultureInfo.InvariantCulture);
        }

        var prefix = trimmed[..prefixLength];
        var suffix = trimmed[prefixLength..];
        var next = int.TryParse(suffix, out var value) ? value + 1 : 2;

        return $"{prefix}{next.ToString(CultureInfo.InvariantCulture)}";
    }

    private void AddInputLine() => _lines.Add(new LineDraft());

    private void AddOutputLine() => _lines.Add(new LineDraft
    {
        LineType = "output",
        ItemId = Definition.ItemId,
        YieldPercentage = "100.0000",
        OutputType = "main"
    });

    private void RemoveLine(LineDraft line)
    {
        if (_lines.Count > 1)
        {
            _lines.Remove(line);
        }
    }

    private void AddOperation()
    {
        var next = _operations.Count == 0
            ? 10
            : _operations
                .Select(operation => int.TryParse(operation.Sequence, out var sequence) ? sequence : 0)
                .DefaultIfEmpty(0)
                .Max() + 10;

        _operations.Add(new OperationDraft { Sequence = next.ToString(CultureInfo.InvariantCulture) });
    }

    private void RemoveOperation(OperationDraft operation)
    {
        if (_operations.Count > 1)
        {
            _operations.Remove(operation);
        }
    }

    private Task CancelAsync() => OnCancel.InvokeAsync();

    private async Task SaveAsync()
    {
        _problem = null;

        if (string.IsNullOrWhiteSpace(_revisionCode))
        {
            _problem = Missing("revisionCode", UiText.T("Give the revision a code."));
            return;
        }

        if (!DateOnly.TryParseExact(_effectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
        {
            _problem = Missing("effectiveFrom", UiText.T("Choose the date this revision takes effect."));
            return;
        }

        DateOnly? effectiveTo = null;

        if (!string.IsNullOrWhiteSpace(_effectiveTo))
        {
            if (!DateOnly.TryParseExact(_effectiveTo, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
            {
                _problem = Missing("effectiveTo", UiText.T("Enter the effective-to date as yyyy-MM-dd or leave it blank."));
                return;
            }

            if (parsedTo < effectiveFrom)
            {
                _problem = Missing("effectiveTo", UiText.T("Effective-to must be on or after effective-from."));
                return;
            }

            effectiveTo = parsedTo;
        }

        if (_lines.Count == 0)
        {
            _problem = Missing("lines", UiText.T("Add at least one bill-of-material line."));
            return;
        }

        var linePayloads = new List<object>();

        for (var index = 0; index < _lines.Count; index++)
        {
            var line = _lines[index];

            if (line.ItemId is not { } itemId)
            {
                _problem = Missing("lines.itemId", UiText.T("Choose an item on bill-of-material line {0}.", index + 1));
                return;
            }

            var item = Items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _problem = Missing("lines.itemId", UiText.T("The item on line {0} is no longer available.", index + 1));
                return;
            }

            if (string.Equals(line.LineType, "output", StringComparison.Ordinal))
            {
                if (!IsProcess)
                {
                    _problem = Missing("lines.lineType", UiText.T("Discrete definitions carry components only; remove the output line."));
                    return;
                }

                var yield = ParseDecimal(line.YieldPercentage);

                if (yield is not { } percentage || percentage <= 0 || percentage > 100)
                {
                    _problem = Missing("lines.plannedYieldPercentage", UiText.T("Enter a planned yield between 0 and 100 on output line {0}.", index + 1));
                    return;
                }

                linePayloads.Add(new
                {
                    lineType = "output",
                    itemId,
                    quantity = new { value = "1.000000", uom = item.BaseUom },
                    plannedYieldPercentage = percentage.ToString("0.0000", CultureInfo.InvariantCulture),
                    outputType = line.OutputType,
                    allocationPercentage = string.IsNullOrWhiteSpace(line.AllocationPercentage)
                        ? null
                        : line.AllocationPercentage.Trim()
                });

                continue;
            }

            if (ParseDecimal(line.Quantity) is not { } quantity || quantity <= 0)
            {
                _problem = Missing("lines.quantity", UiText.T("Enter a positive quantity on bill-of-material line {0}.", index + 1));
                return;
            }

            decimal scrapFactor = 0;

            if (!string.IsNullOrWhiteSpace(line.ScrapFactor))
            {
                if (ParseDecimal(line.ScrapFactor) is not { } scrap || scrap < 0 || scrap > 100)
                {
                    _problem = Missing("lines.scrapFactor", UiText.T("Enter a scrap factor between 0 and 100 on line {0}.", index + 1));
                    return;
                }

                scrapFactor = scrap;
            }

            linePayloads.Add(new
            {
                lineType = "input",
                itemId,
                quantity = new { value = quantity.ToString("0.000000", CultureInfo.InvariantCulture), uom = item.BaseUom },
                scrapFactor = scrapFactor.ToString("0.0000", CultureInfo.InvariantCulture),
                issuePolicy = line.IssuePolicy
            });
        }

        if (_operations.Count == 0)
        {
            _problem = Missing("operations", UiText.T("Add at least one routing operation."));
            return;
        }

        var operationPayloads = new List<object>();
        var sequences = new HashSet<int>();

        for (var index = 0; index < _operations.Count; index++)
        {
            var operation = _operations[index];

            if (!int.TryParse(operation.Sequence.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
                || sequence is < 1 or > 9999)
            {
                _problem = Missing("operations.sequence", UiText.T("Enter a whole number from 1 to 9999 for operation {0}.", index + 1));
                return;
            }

            if (!sequences.Add(sequence))
            {
                _problem = Missing("operations.sequence", UiText.T("Operation sequence {0} appears twice.", sequence));
                return;
            }

            if (operation.WorkCenterId is not { } workCenterId)
            {
                _problem = Missing("operations.workCenterId", UiText.T("Choose a work center for operation {0}.", sequence));
                return;
            }

            if (!int.TryParse(operation.SetupMinutes.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var setup) || setup < 0)
            {
                _problem = Missing("operations.setupMinutes", UiText.T("Enter setup minutes as a whole number for operation {0}.", sequence));
                return;
            }

            if (ParseDecimal(operation.RunMinutes) is not { } runMinutes || runMinutes < 0)
            {
                _problem = Missing("operations.runTimeMinutesPerUnit", UiText.T("Enter minutes per unit as a non-negative number for operation {0}.", sequence));
                return;
            }

            operationPayloads.Add(new
            {
                sequence,
                workCenterId,
                setupMinutes = setup,
                runTimeMinutesPerUnit = runMinutes.ToString("0.0000", CultureInfo.InvariantCulture),
                instructions = string.IsNullOrWhiteSpace(operation.Instructions) ? null : operation.Instructions.Trim()
            });
        }

        var body = new
        {
            revisionCode = _revisionCode.Trim().ToUpperInvariant(),
            effectiveFrom = _effectiveFrom,
            effectiveTo = effectiveTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            lines = linePayloads,
            operations = operationPayloads
        };

        _busy = true;

        var result = Editing && Source is not null
            ? await Api.PutAsync<ProductionDefinitionRevision>(
                $"production-definitions/{Definition.Id}/revisions/{Source.Id}",
                body,
                ifMatch: Source.Version)
            : await Api.PostAsync<ProductionDefinitionRevision>(
                $"production-definitions/{Definition.Id}/revisions",
                body);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        await OnSaved.InvokeAsync(result.Value.Id);
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString()[..8] : $"{item.Code} · {item.Name}";
    }

    private static decimal? ParseDecimal(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return decimal.TryParse(
            raw.Trim().Replace(',', '.'),
            NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out var value)
            ? value
            : null;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
