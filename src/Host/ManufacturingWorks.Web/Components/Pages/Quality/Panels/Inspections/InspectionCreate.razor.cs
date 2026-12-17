using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Inspections;

public partial class InspectionCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public bool Compact { get; set; }

    [Parameter] public EventCallback<Inspection> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private CreatePanel? _panel;
    private bool _busy;
    private bool _loadingSources;
    private bool _manualSource;
    private ApiProblem? _problem;
    private ApiProblem? _sourceProblem;
    private Guid? _inspectionItemId;
    private string _inspectionSourceType = "goods_receipt";
    private Guid? _selectedSourceEventId;
    private string _manualReference = "";
    private string _inspectionQuantity = "";
    private string _inspectionUom = "";
    private List<InspectionSourceEvent> _sourceEvents = [];

    private string SourceEventHint =>
        _inspectionItemId is null
            ? "Choose an item to list its held receipts, production outputs, or returns."
            : _loadingSources
                ? "Looking up held source events…"
                : _sourceProblem is not null
                    ? _sourceProblem.Message
                    : _sourceEvents.Count == 0
                        ? "No quality-held source events exist for this item and source type."
                        : _sourceEvents.All(x => x.ExistingInspectionId is not null)
                            ? "Every held source event already has an inspection. Use a legacy reference only for an offline source."
                            : "Select the held source event this inspection covers.";

    private async Task InspectionItemChangedAsync()
    {
        var item = Items.FirstOrDefault(x => x.Id == _inspectionItemId);

        if (item is not null && !string.IsNullOrWhiteSpace(item.BaseUom))
        {
            _inspectionUom = item.BaseUom;
        }

        _inspectionQuantity = "";
        await LoadSourceEventsAsync();
    }

    private async Task SourceTypeChangedAsync()
    {
        _inspectionQuantity = "";
        await LoadSourceEventsAsync();
    }

    private async Task LoadSourceEventsAsync()
    {
        _selectedSourceEventId = null;
        _sourceProblem = null;
        _sourceEvents = [];

        if (EntityId is not { } entityId || _inspectionItemId is not { } itemId)
        {
            return;
        }

        _loadingSources = true;
        var result = await Api.GetAllAsync<InspectionSourceEvent>(
            $"inspections/source-events?legalEntityId={entityId}&itemId={itemId}&sourceType={_inspectionSourceType}");
        _loadingSources = false;

        if (!result.Ok || result.Value is null)
        {
            _sourceProblem = result.Problem;
            return;
        }

        _sourceEvents = result.Value.ToList();
    }

    private void SourceEventChanged()
    {
        _sourceProblem = null;
        var option = _selectedSourceEventId is { } eventId
            ? _sourceEvents.FirstOrDefault(x => x.EventId == eventId)
            : null;

        if (option is null)
        {
            return;
        }

        _inspectionQuantity = option.Quantity.Value;
        _inspectionUom = option.Quantity.Uom;
    }

    private void SourceModeChanged()
    {
        _problem = null;
        _selectedSourceEventId = null;
        _manualReference = "";
    }

    private static string SourceEventLabel(InspectionSourceEvent option)
    {
        var parts = new List<string> { option.DocumentNumber };

        if (!string.IsNullOrWhiteSpace(option.LotCode))
        {
            parts.Add($"lot {option.LotCode}");
        }
        else if (option.LotId is { } lotId)
        {
            parts.Add($"lot {lotId.ToString()[..8]}…");
        }

        parts.Add($"{Display.Quantity(option.Quantity)}");

        if (!string.IsNullOrWhiteSpace(option.ExistingInspectionNumber))
        {
            parts.Add($"already inspected {option.ExistingInspectionNumber}");
        }

        return string.Join(" · ", parts);
    }

    public void Close() => _panel?.Close();

    private async Task CreateInspectionAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId || _inspectionItemId is not { } itemId)
        {
            _problem = QualitySupport.Missing("itemId", "Choose an item.");
            return;
        }

        if (Items.All(x => x.Id != itemId))
        {
            _problem = QualitySupport.Missing("itemId", "The item is no longer in this list.");
            return;
        }

        InspectionSourceEvent? selectedSourceEvent = null;
        string sourceEventId;

        if (_manualSource)
        {
            if (string.IsNullOrWhiteSpace(_manualReference))
            {
                _problem = QualitySupport.Missing("sourceEventId", "Enter the legacy source reference.");
                return;
            }

            sourceEventId = _manualReference.Trim();
        }
        else
        {
            selectedSourceEvent = _selectedSourceEventId is { } eventId
                ? _sourceEvents.FirstOrDefault(x => x.EventId == eventId)
                : null;

            if (selectedSourceEvent is null)
            {
                _problem = QualitySupport.Missing("sourceEventId", "Choose a held source event.");
                return;
            }

            if (!string.IsNullOrWhiteSpace(selectedSourceEvent.ExistingInspectionNumber))
            {
                _problem = new ApiProblem(
                    "QUALITY_SOURCE_ALREADY_INSPECTED",
                    $"This source event already has inspection {selectedSourceEvent.ExistingInspectionNumber}.",
                    409,
                    new Dictionary<string, string> { ["sourceEventId"] = "Already inspected." });
                return;
            }

            sourceEventId = selectedSourceEvent.EventId.ToString();
        }

        if (!QualitySupport.TryPositive(_inspectionQuantity, out _))
        {
            _problem = QualitySupport.Missing("quantity", "Enter a quantity greater than zero.");
            return;
        }

        if (string.IsNullOrWhiteSpace(_inspectionUom))
        {
            _problem = QualitySupport.Missing("uom", "Enter the unit of measure.");
            return;
        }

        var quantity = selectedSourceEvent is null
            ? new { value = _inspectionQuantity.Trim(), uom = _inspectionUom.Trim() }
            : new { value = selectedSourceEvent.Quantity.Value, uom = selectedSourceEvent.Quantity.Uom };
        object payload = selectedSourceEvent is null
            ? new
            {
                itemId,
                legalEntityId = entityId,
                sourceType = _inspectionSourceType,
                sourceEventId,
                quantity,
            }
            : new
            {
                itemId,
                legalEntityId = entityId,
                sourceType = _inspectionSourceType,
                sourceEventId,
                sourceDocumentId = selectedSourceEvent.SourceDocumentId,
                lotId = selectedSourceEvent.LotId,
                quantity,
            };

        _busy = true;
        var result = await Api.PostAsync<Inspection>("inspections", payload);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _inspectionItemId = null;
        _inspectionSourceType = "goods_receipt";
        _manualSource = false;
        _manualReference = "";
        _selectedSourceEventId = null;
        _sourceEvents = [];
        _sourceProblem = null;
        _inspectionQuantity = "";
        _inspectionUom = "";
        await OnCreated.InvokeAsync(result.Value);
    }
}
