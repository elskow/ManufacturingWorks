using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Definitions;

public partial class DefinitionCreate
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Facility> Facilities { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<WorkCenter> WorkCenters { get; set; } = [];

    [Parameter] public EventCallback<ProductionDefinition> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

    private sealed class LineDraft
    {
        public Guid? ItemId { get; set; }
        public string Quantity { get; set; } = "1.000000";
        public string IssuePolicy { get; set; } = "manual";
    }

    private sealed class OperationDraft
    {
        public Guid? WorkCenterId { get; set; }
        public string SetupMinutes { get; set; } = "0";
        public string RunMinutes { get; set; } = "1.0000";
    }

    private ApiProblem? _problem;
    private bool _busy;
    private Guid? _itemId;
    private string _code = "";
    private string _name = "";
    private string _model = "discrete";
    private Guid? _facilityId;
    private string _revisionCode = "A";
    private string _effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private List<LineDraft> _lines = [new()];
    private List<OperationDraft> _operations = [new()];

    private void AddLine() => _lines.Add(new LineDraft());

    private void RemoveLine(LineDraft line) => _lines.Remove(line);

    private void AddOperation() => _operations.Add(new OperationDraft());

    private void RemoveOperation(OperationDraft operation) => _operations.Remove(operation);

    private async Task CreateAsync()
    {
        _problem = null;

        if (_itemId is not { } itemId)
        {
            _problem = Missing("itemId", UiText.T("Choose the item this definition produces."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_code))
        {
            _problem = Missing("code", UiText.T("Give the definition a code."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_revisionCode))
        {
            _problem = Missing("revisionCode", UiText.T("Give the first revision a code."));
            return;
        }

        if (!DateOnly.TryParseExact(_effectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            _problem = Missing("effectiveFrom", UiText.T("Choose the date this revision takes effect."));
            return;
        }

        var linePayloads = new List<object>();

        foreach (var line in _lines)
        {
            if (line.ItemId is not { } componentId)
            {
                _problem = Missing("lines", UiText.T("Choose a component on every line."));
                return;
            }

            if (!TryQuantity(line.Quantity, out var quantity))
            {
                _problem = Missing("lines.quantity", UiText.T("Enter a positive quantity on every component line."));
                return;
            }

            var unit = Items.FirstOrDefault(x => x.Id == componentId)?.BaseUom ?? "";

            linePayloads.Add(new
            {
                lineType = "input",
                itemId = componentId,
                quantity = new { value = quantity, uom = unit },
                issuePolicy = line.IssuePolicy
            });
        }

        if (string.Equals(_model, "process", StringComparison.Ordinal))
        {
            var outputUnit = Items.FirstOrDefault(x => x.Id == itemId)?.BaseUom ?? "";

            linePayloads.Add(new
            {
                lineType = "output",
                itemId,
                quantity = new { value = "1.000000", uom = outputUnit },
                plannedYieldPercentage = "100.0000",
                outputType = "main"
            });
        }
        else if (linePayloads.Count == 0)
        {
            _problem = Missing("lines", UiText.T("A discrete definition needs at least one component line."));
            return;
        }

        var operations = new List<object>();

        for (var index = 0; index < _operations.Count; index++)
        {
            var operation = _operations[index];

            if (operation.WorkCenterId is not { } workCenterId)
            {
                _problem = Missing("operations.workCenterId", UiText.T("Choose a work center on every operation."));
                return;
            }

            if (!int.TryParse(operation.SetupMinutes.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var setup) || setup < 0)
            {
                _problem = Missing("operations.setupMinutes", UiText.T("Enter setup minutes as a whole number."));
                return;
            }

            if (!TryRunTime(operation.RunMinutes, out var runTime))
            {
                _problem = Missing("operations.runTimeMinutesPerUnit", UiText.T("Enter minutes per unit as a positive number."));
                return;
            }

            operations.Add(new
            {
                sequence = (index + 1) * 10,
                workCenterId,
                setupMinutes = setup,
                runTimeMinutesPerUnit = runTime
            });
        }

        _busy = true;

        var definitionResult = await Api.PostAsync<ProductionDefinition>(
            "production-definitions",
            new
            {
                legalEntityId = EntityId,
                itemId,
                code = _code.Trim().ToUpperInvariant(),
                name = string.IsNullOrWhiteSpace(_name) ? null : _name.Trim(),
                productionModel = _model,
                facilityId = _facilityId
            });

        if (!definitionResult.Ok || definitionResult.Value is null)
        {
            _busy = false;
            _problem = ManufacturingProblems.Humanize(definitionResult.Problem);
            return;
        }

        var definition = definitionResult.Value;

        var revisionResult = await Api.PostAsync<ProductionDefinitionRevision>(
            $"production-definitions/{definition.Id}/revisions",
            new
            {
                revisionCode = _revisionCode.Trim().ToUpperInvariant(),
                effectiveFrom = _effectiveFrom,
                lines = linePayloads,
                operations
            });

        if (!revisionResult.Ok || revisionResult.Value is null)
        {
            _busy = false;
            _problem = ManufacturingProblems.Humanize(revisionResult.Problem);
            await OnCreated.InvokeAsync(definition);
            return;
        }

        var activation = await Api.PostAsync<ProductionDefinition>(
            $"production-definitions/{definition.Id}/activate-revision",
            new { revisionId = revisionResult.Value.Id });

        _busy = false;

        if (!activation.Ok || activation.Value is null)
        {
            _problem = ManufacturingProblems.Humanize(activation.Problem);
            await OnCreated.InvokeAsync(definition);
            return;
        }

        await OnCreated.InvokeAsync(activation.Value);
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "create-production-definition");
    }

    private static bool TryQuantity(string raw, out string formatted) =>
        TryDecimal(raw, "0.000000", out formatted);

    private static bool TryRunTime(string raw, out string formatted) =>
        TryDecimal(raw, "0.0000", out formatted);

    private static bool TryDecimal(string raw, string format, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return false;
        }

        formatted = value.ToString(format, CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
