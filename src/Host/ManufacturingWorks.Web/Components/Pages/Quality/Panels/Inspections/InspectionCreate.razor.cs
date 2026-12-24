using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Inspections;

public partial class InspectionCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<LotView> Lots { get; set; } = [];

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
    private string _manualSourceDocumentId = "";
    private Guid? _manualLotId;
    private string _inspectionQuantity = "";
    private string _inspectionUom = "";
    private List<InspectionSourceEvent> _sourceEvents = [];

    private IReadOnlyList<LotView> MatchingLots =>
        _inspectionItemId is not { } itemId
            ? []
            : Lots
                .Where(lot => lot.ItemId == itemId)
                .OrderBy(lot => lot.Code, StringComparer.Ordinal)
                .ToArray();

    private string SourceEventHint =>
        _inspectionItemId is null
            ? UiText.T("Choose an item to list its held receipts, production outputs, or returns.")
            : _loadingSources
                ? UiText.T("Looking up held source events…")
                : _sourceProblem is not null
                    ? _sourceProblem.Message
                    : _sourceEvents.Count == 0
                        ? UiText.T("No quality-held source events exist for this item and source type.")
                        : _sourceEvents.All(x => x.ExistingInspectionId is not null)
                            ? UiText.T("Every held source event already has an inspection. Use a legacy reference only for an offline source.")
                            : UiText.T("Select the held source event this inspection covers.");

    private async Task InspectionItemChangedAsync()
    {
        var item = Items.FirstOrDefault(x => x.Id == _inspectionItemId);

        if (item is not null && !string.IsNullOrWhiteSpace(item.BaseUom))
        {
            _inspectionUom = item.BaseUom;
        }

        _inspectionQuantity = "";
        _manualLotId = null;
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
        _manualSourceDocumentId = "";
        _manualLotId = null;
    }

    private static string SourceEventLabel(InspectionSourceEvent option)
    {
        var parts = new List<string> { option.DocumentNumber };

        if (!string.IsNullOrWhiteSpace(option.LotCode))
        {
            parts.Add(UiText.T("lot {0}", option.LotCode));
        }
        else if (option.LotId is { } lotId)
        {
            parts.Add(UiText.T("lot {0}…", lotId.ToString()[..8]));
        }

        parts.Add($"{Display.Quantity(option.Quantity)}");

        if (!string.IsNullOrWhiteSpace(option.ExistingInspectionNumber))
        {
            parts.Add(UiText.T("already inspected {0}", option.ExistingInspectionNumber));
        }

        return string.Join(" · ", parts);
    }

    public void Close() => _panel?.Close();

    private async Task CreateInspectionAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId || _inspectionItemId is not { } itemId)
        {
            _problem = QualitySupport.Missing("itemId", UiText.T("Choose an item."));
            return;
        }

        if (Items.All(x => x.Id != itemId))
        {
            _problem = QualitySupport.Missing("itemId", UiText.T("The item is no longer in this list."));
            return;
        }

        InspectionSourceEvent? selectedSourceEvent = null;
        string sourceEventId;

        Guid? manualSourceDocumentId = null;

        if (_manualSource)
        {
            if (string.IsNullOrWhiteSpace(_manualReference))
            {
                _problem = QualitySupport.Missing("sourceEventId", UiText.T("Enter the legacy source reference."));
                return;
            }

            if (!Guid.TryParse(_manualSourceDocumentId, out var parsedSourceDocumentId)
                || parsedSourceDocumentId == Guid.Empty)
            {
                _problem = QualitySupport.Missing("sourceDocumentId", UiText.T("Enter the source document identifier."));
                return;
            }

            if (_manualLotId is not { } manualLotId
                || !MatchingLots.Any(lot => lot.Id == manualLotId))
            {
                _problem = QualitySupport.Missing("lotId", UiText.T("Choose the lot for the legacy source."));
                return;
            }

            sourceEventId = _manualReference.Trim();
            manualSourceDocumentId = parsedSourceDocumentId;
        }
        else
        {
            selectedSourceEvent = _selectedSourceEventId is { } eventId
                ? _sourceEvents.FirstOrDefault(x => x.EventId == eventId)
                : null;

            if (selectedSourceEvent is null)
            {
                _problem = QualitySupport.Missing("sourceEventId", UiText.T("Choose a held source event."));
                return;
            }

            if (!string.IsNullOrWhiteSpace(selectedSourceEvent.ExistingInspectionNumber))
            {
                _problem = new ApiProblem(
                    "QUALITY_SOURCE_ALREADY_INSPECTED",
                    UiText.T("This source event already has inspection {0}.", selectedSourceEvent.ExistingInspectionNumber),
                    409,
                    new Dictionary<string, string> { ["sourceEventId"] = UiText.T("Already inspected.") });
                return;
            }

            sourceEventId = selectedSourceEvent.EventId.ToString();
        }

        if (!QualitySupport.TryPositive(_inspectionQuantity, out _))
        {
            _problem = QualitySupport.Missing("quantity", UiText.T("Enter a quantity greater than zero."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_inspectionUom))
        {
            _problem = QualitySupport.Missing("uom", UiText.T("Enter the unit of measure."));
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
                sourceDocumentId = manualSourceDocumentId,
                lotId = _manualLotId,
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
        _manualSourceDocumentId = "";
        _manualLotId = null;
        _selectedSourceEventId = null;
        _sourceEvents = [];
        _sourceProblem = null;
        _inspectionQuantity = "";
        _inspectionUom = "";
        await OnCreated.InvokeAsync(result.Value);
    }
}
