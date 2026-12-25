using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Nonconformances;

public partial class NonconformanceCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<LotView> Lots { get; set; } = [];

    [Parameter] public IReadOnlyList<Inspection> Inspections { get; set; } = [];

    [Parameter] public IReadOnlyList<QualityReasonCode> ReasonCodes { get; set; } = [];

    [Parameter] public IReadOnlyList<Membership> Members { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Suppliers { get; set; } = [];

    [Parameter] public IReadOnlyList<PurchaseOrder> PurchaseOrders { get; set; } = [];

    [Parameter] public bool Compact { get; set; }

    [Parameter] public EventCallback<Nonconformance> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private CreatePanel? _panel;
    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _nonconformanceItemId;
    private Guid? _nonconformanceInspectionId;
    private Guid? _nonconformanceLotId;
    private string _nonconformanceQuantity = "";
    private string _nonconformanceReason = "";
    private string _detectedAt = DefaultDetectedAt();
    private string _severity = "major";
    private string _sourceType = "other";
    private Guid? _supplierId;
    private Guid? _purchaseOrderId;
    private Guid? _ownerId;
    private string _dueDate = "";
    private string _containment = "";

    private IEnumerable<Item> ActiveItems => Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Membership> ActiveMembers =>
        Members.Where(x => x.Status == "active").OrderBy(x => x.Email, StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<QualityReasonCode> ActiveReasonCodes =>
        ReasonCodes
            .Where(x => x.IsActive)
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToArray();

    private IReadOnlyList<BusinessPartner> SelectableSuppliers =>
        Suppliers
            .Where(x => x.IsSupplier && x.IsActive)
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToArray();

    private IReadOnlyList<PurchaseOrder> SelectablePurchaseOrders =>
        PurchaseOrders
            .Where(order => EntityId is null || order.LegalEntityId == EntityId)
            .OrderByDescending(order => order.DocumentNumber, StringComparer.Ordinal)
            .ToArray();

    private IReadOnlyList<Inspection> MatchingInspections =>
        _nonconformanceItemId is not { } itemId
            ? []
            : Inspections
                .Where(inspection => inspection.ItemId == itemId)
                .OrderByDescending(inspection => inspection.InspectionNumber, StringComparer.Ordinal)
                .ToArray();

    private IReadOnlyList<LotView> MatchingLots =>
        _nonconformanceItemId is not { } itemId
            ? []
            : Lots
                .Where(lot => lot.ItemId == itemId)
                .OrderBy(lot => lot.Code, StringComparer.Ordinal)
                .ToArray();

    private string MatchingInspectionsHint => _nonconformanceItemId is null
        ? UiText.T("Choose an item to see its inspections.")
        : MatchingInspections.Count == 0
            ? UiText.T("No inspections exist for this item yet.")
            : UiText.T("{0} inspection(s) for this item.", MatchingInspections.Count);

    private string MatchingLotsHint => _nonconformanceItemId is null
        ? UiText.T("Choose an item to see its lots.")
        : MatchingLots.Count == 0
            ? UiText.T("No lots are recorded for this item.")
            : UiText.T("{0} lot(s) for this item.", MatchingLots.Count);

    public void Close() => _panel?.Close();

    private Guid? SelectedInspectionLotId =>
        _nonconformanceInspectionId is { } inspectionId
            ? Inspections.FirstOrDefault(x => x.Id == inspectionId)?.LotId
            : null;

    private string SelectedInspectionLotHint =>
        _nonconformanceInspectionId is null
            ? ""
            : SelectedInspectionLotId is { } lotId
                ? UiText.T("Inspection lot: {0}", Lots.FirstOrDefault(x => x.Id == lotId)?.Code ?? QualitySupport.ShortId(lotId))
                : UiText.T("The selected inspection has no lot.");

    private static string DefaultDetectedAt() =>
        DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private void NonconformanceItemChanged()
    {
        _nonconformanceInspectionId = null;
        _nonconformanceLotId = null;
        _problem = null;
    }

    private void NonconformanceInspectionChanged()
    {
        _problem = null;

        if (_nonconformanceInspectionId is { } inspectionId
            && Inspections.FirstOrDefault(x => x.Id == inspectionId)?.LotId is { } lotId)
        {
            _nonconformanceLotId = lotId;
        }
    }

    private void PurchaseOrderChanged()
    {
        _problem = null;

        if (_purchaseOrderId is { } purchaseOrderId)
        {
            var purchaseOrder = PurchaseOrders.FirstOrDefault(x => x.Id == purchaseOrderId);

            if (purchaseOrder is not null)
            {
                _supplierId = purchaseOrder.SupplierId;
            }
        }
    }

    private void SupplierChanged()
    {
        _problem = null;

        if (_purchaseOrderId is { } purchaseOrderId
            && _supplierId != PurchaseOrders.FirstOrDefault(x => x.Id == purchaseOrderId)?.SupplierId)
        {
            _purchaseOrderId = null;
        }
    }

    private static bool TryDetectedAt(string value, out DateTimeOffset detectedAt)
    {
        detectedAt = default;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(
                value.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return false;
        }

        detectedAt = parsed.ToUniversalTime();
        return true;
    }

    private async Task CreateNonconformanceAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId || _nonconformanceItemId is not { } itemId)
        {
            _problem = QualitySupport.Missing("itemId", UiText.T("Choose an item."));
            return;
        }

        if (_nonconformanceInspectionId is null && _nonconformanceLotId is null)
        {
            _problem = new ApiProblem(
                "WEB_VALIDATION_FAILED",
                UiText.T("A nonconformance needs an inspection or a lot reference for the affected stock."),
                0,
                new Dictionary<string, string>
                {
                    ["inspectionId"] = UiText.T("Choose an inspection or a lot."),
                    ["lotId"] = UiText.T("Choose an inspection or a lot.")
                });
            return;
        }

        var selectedInspection = _nonconformanceInspectionId is { } inspectionId
            ? Inspections.FirstOrDefault(inspection => inspection.Id == inspectionId && inspection.ItemId == itemId)
            : null;

        if (_nonconformanceInspectionId is not null && selectedInspection is null)
        {
            _problem = QualitySupport.Missing("inspectionId", UiText.T("The inspection must belong to the selected item."));
            return;
        }

        if (selectedInspection?.LotId is { } inspectionLotId
            && _nonconformanceLotId is { } chosenLot
            && chosenLot != inspectionLotId)
        {
            _problem = QualitySupport.Missing("lotId", UiText.T("The lot must match the selected inspection."));
            return;
        }

        var effectiveLotId = selectedInspection?.LotId ?? _nonconformanceLotId;

        if (effectiveLotId is { } lotId
            && !Lots.Any(lot => lot.Id == lotId && lot.ItemId == itemId))
        {
            _problem = QualitySupport.Missing("lotId", UiText.T("The lot must belong to the selected item."));
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == itemId);

        if (item is null || !QualitySupport.TryPositive(_nonconformanceQuantity, out _))
        {
            _problem = QualitySupport.Missing("quantityAffected", UiText.T("Choose an item and enter a quantity greater than zero."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_nonconformanceReason)
            || !ActiveReasonCodes.Any(reason => string.Equals(reason.Code, _nonconformanceReason, StringComparison.OrdinalIgnoreCase)))
        {
            _problem = QualitySupport.Missing("reasonCode", UiText.T("Choose an active reason code."));
            return;
        }

        if (!TryDetectedAt(_detectedAt, out var detectedAtValue))
        {
            _problem = QualitySupport.Missing("detectedAt", UiText.T("Enter a valid detected-at date and time."));
            return;
        }

        DateOnly? dueDate = null;

        if (!string.IsNullOrWhiteSpace(_dueDate))
        {
            if (!QualitySupport.TryDate(_dueDate, out var parsedDueDate))
            {
                _problem = QualitySupport.Missing("dueDate", UiText.T("Enter the due date as yyyy-MM-dd."));
                return;
            }

            dueDate = parsedDueDate;
        }

        _busy = true;
        var result = await Api.PostAsync<Nonconformance>("nonconformances", new
        {
            itemId,
            legalEntityId = entityId,
            inspectionId = _nonconformanceInspectionId,
            lotId = effectiveLotId,
            quantityAffected = new { value = _nonconformanceQuantity, uom = item.BaseUom },
            reasonCode = _nonconformanceReason.Trim(),
            detectedAt = detectedAtValue,
            severity = _severity,
            sourceType = _sourceType,
            supplierId = _supplierId,
            purchaseOrderId = _purchaseOrderId,
            ownerId = _ownerId,
            dueDate,
            containment = string.IsNullOrWhiteSpace(_containment) ? null : _containment.Trim()
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _nonconformanceItemId = null;
        _nonconformanceInspectionId = null;
        _nonconformanceLotId = null;
        _nonconformanceQuantity = "";
        _nonconformanceReason = "";
        _detectedAt = DefaultDetectedAt();
        _severity = "major";
        _sourceType = "other";
        _supplierId = null;
        _purchaseOrderId = null;
        _ownerId = null;
        _dueDate = "";
        _containment = "";
        await OnCreated.InvokeAsync(result.Value);
    }
}
