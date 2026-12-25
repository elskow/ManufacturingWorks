using Microsoft.AspNetCore.Components;
using System.Globalization;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Nonconformances;

public partial class NonconformancesPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? Preselect { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<Item> _items = [];
    private List<LotView> _lots = [];
    private List<Inspection> _inspections = [];
    private List<Nonconformance> _nonconformances = [];
    private List<QualityReasonCode> _reasonCodes = [];
    private List<Membership> _members = [];
    private List<BusinessPartner> _suppliers = [];
    private List<PurchaseOrder> _purchaseOrders = [];
    private List<Facility> _facilities = [];
    private string _nonconformanceFilter = "";
    private string? _nonconformanceStatusFilter;
    private string _nonconformanceSupplierFilter = "";
    private string _nonconformancePurchaseOrderFilter = "";
    private Nonconformance? _selectedNonconformance;
    private NonconformanceCreate? _nonconformanceCreate;
    private Guid? _appliedPreselect;
    private Guid? _loadedEntityId;

    private Nonconformance? _dispositionNonconformance;
    private string _dispositionDecision = "accept";
    private string _dispositionQuantity = "";
    private bool _loadingDispositionContext;
    private string? _dispositionContextProblem;
    private List<StockBalanceRow> _dispositionStockRows = [];
    private Dictionary<Guid, string> _dispositionWarehouseCodes = [];
    private Dictionary<Guid, string> _dispositionLocationCodes = [];
    private bool _dispositionRework;
    private string _reworkPlannedStart = "";
    private string _reworkPlannedFinish = "";
    private Guid? _reworkFacilityId;
    private (Guid Id, string Number, Guid LegalEntityId)? _createdReworkOrder;

    private Nonconformance? _editingNonconformance;
    private string _editSeverity = "major";
    private Guid? _editSupplierId;
    private Guid? _editPurchaseOrderId;
    private Guid? _editOwnerId;
    private string _editDueDate = "";
    private string _editContainment = "";
    private Nonconformance? _correctingNonconformance;
    private string _correctionReasonCode = "";
    private Guid? _correctionSuccessorId;
    private Nonconformance? _voidingNonconformance;
    private string _voidReason = "";

    private bool CanRecord => Session.HasPermission("quality.nonconformance.record");

    private bool CanDecide => Session.HasPermission("quality.disposition.decide");

    private IReadOnlyList<QualityReasonCode> ActiveReasonCodes =>
        _reasonCodes
            .Where(x => x.IsActive)
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToArray();

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId != _loadedEntityId)
        {
            _loadedEntityId = EntityId;
            _pageProblem = null;
            _actionProblem = null;
            _success = null;
            _selectedNonconformance = null;
            _editingNonconformance = null;
            _dispositionNonconformance = null;
            _correctingNonconformance = null;
            _voidingNonconformance = null;
            _voidReason = "";
            _appliedPreselect = null;
            _nonconformanceStatusFilter = null;
            _nonconformanceFilter = "";
            _nonconformanceSupplierFilter = "";
            _nonconformancePurchaseOrderFilter = "";
            _dispositionRework = false;
            _reworkPlannedStart = "";
            _reworkPlannedFinish = "";
            _reworkFacilityId = null;
            _createdReworkOrder = null;

            if (EntityId is null)
            {
                _items = [];
                _lots = [];
                _inspections = [];
                _nonconformances = [];
                _reasonCodes = [];
                _members = [];
                _suppliers = [];
                _purchaseOrders = [];
                _facilities = [];
            }
            else
            {
                await LoadAsync();
            }
        }

        ApplyPreselect();
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var items = await Api.GetAllAsync<Item>("items");
        var lots = await Api.GetAllAsync<LotView>("lots");
        var inspections = await Api.GetAllAsync<Inspection>($"inspections?legalEntityId={entityId}");
        var nonconformances = await Api.GetAllAsync<Nonconformance>($"nonconformances?legalEntityId={entityId}");
        var reasonCodes = await Api.GetAllAsync<QualityReasonCode>("quality-reason-codes");
        var members = await Api.GetAllAsync<Membership>("memberships");
        var suppliers = await Api.GetAllAsync<BusinessPartner>($"business-partners?legalEntityId={entityId}&supplier=true");
        var purchaseOrders = await Api.GetAllAsync<PurchaseOrder>($"purchase-orders?legalEntityId={entityId}");
        var facilities = await Api.GetAllAsync<Facility>("facilities");

        if (EntityId != entityId)
        {
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!inspections.Ok || inspections.Value is null)
        {
            _pageProblem = inspections.Problem;
            return;
        }

        if (!nonconformances.Ok || nonconformances.Value is null)
        {
            _pageProblem = nonconformances.Problem;
            return;
        }

        if (!reasonCodes.Ok || reasonCodes.Value is null)
        {
            _pageProblem = reasonCodes.Problem;
            return;
        }

        _items = items.Value;
        _lots = lots.Ok && lots.Value is not null ? lots.Value : [];
        _inspections = inspections.Value;
        _nonconformances = nonconformances.Value;
        _reasonCodes = reasonCodes.Value;
        _members = members.Ok && members.Value is not null ? members.Value : [];
        _suppliers = suppliers.Ok && suppliers.Value is not null ? suppliers.Value : [];
        _purchaseOrders = purchaseOrders.Ok && purchaseOrders.Value is not null ? purchaseOrders.Value : [];
        _facilities = facilities.Ok && facilities.Value is not null
            ? facilities.Value
                .Where(x => x.LegalEntityId == entityId && x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ToList()
            : [];
    }

    private IReadOnlyList<BusinessPartner> SupplierOptions =>
        _suppliers
            .Where(x => x.IsSupplier)
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToArray();

    private IReadOnlyList<PurchaseOrder> PurchaseOrderOptions =>
        _purchaseOrders
            .OrderByDescending(x => x.DocumentNumber, StringComparer.Ordinal)
            .ToArray();

    private IReadOnlyList<BusinessPartner> EditSupplierOptions =>
        _suppliers
            .Where(x => x.IsSupplier && (x.IsActive || x.Id == _editSupplierId))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToArray();

    private string SupplierLabel(Nonconformance nonconformance)
    {
        var code = nonconformance.SupplierCode?.Trim() ?? "";
        var name = nonconformance.SupplierName?.Trim() ?? "";

        if (code.Length > 0 || name.Length > 0)
        {
            return code.Length == 0 ? name : name.Length == 0 ? code : $"{code} · {name}";
        }

        if (nonconformance.SupplierId is not { } supplierId)
        {
            return "—";
        }

        var supplier = _suppliers.FirstOrDefault(x => x.Id == supplierId);
        return supplier is null ? QualitySupport.ShortId(supplierId) : $"{supplier.Code} · {supplier.Name}";
    }

    private static string PurchaseOrderLabel(Nonconformance nonconformance) =>
        !string.IsNullOrWhiteSpace(nonconformance.PurchaseOrderNumber)
            ? nonconformance.PurchaseOrderNumber
            : QualitySupport.ShortId(nonconformance.PurchaseOrderId);

    private string OwnerLabel(Guid? ownerId) =>
        ownerId is not { } owner
            ? UiText.T("Unassigned")
            : _members.FirstOrDefault(x => x.UserId == owner)?.Email
                ?? (owner == Session.UserId ? Session.Email : null)
                ?? QualitySupport.ShortId(owner);

    private void ApplyPreselect()
    {
        if (!Active
            || Preselect is not { } nonconformanceId
            || _appliedPreselect == nonconformanceId
            || _nonconformances.Count == 0)
        {
            return;
        }

        var nonconformance = _nonconformances.FirstOrDefault(x => x.Id == nonconformanceId);

        if (nonconformance is null)
        {
            return;
        }

        _appliedPreselect = nonconformanceId;
        _selectedNonconformance = nonconformance;
    }

    private void SelectNonconformance(Nonconformance nonconformance) =>
        _selectedNonconformance = _selectedNonconformance?.Id == nonconformance.Id ? null : nonconformance;

    private async Task NonconformanceCreatedAsync(Nonconformance nonconformance)
    {
        _nonconformanceCreate?.Close();
        _success = UiText.T("Nonconformance {0} recorded.", nonconformance.NonconformanceNumber);
        await LoadAsync();
    }

    private async Task StartDispositionAsync(Nonconformance nonconformance)
    {
        _actionProblem = null;
        _success = null;
        _createdReworkOrder = null;
        _selectedNonconformance = null;
        _dispositionNonconformance = nonconformance;
        _dispositionDecision = "accept";
        _dispositionRework = false;
        _reworkPlannedStart = "";
        _reworkPlannedFinish = "";
        _reworkFacilityId = null;
        _dispositionQuantity = nonconformance.RemainingQuantity.Amount.ToString("0.######", CultureInfo.InvariantCulture);
        await LoadDispositionContextAsync(nonconformance);
    }

    private async Task LoadDispositionContextAsync(Nonconformance nonconformance)
    {
        _dispositionStockRows = [];
        _dispositionWarehouseCodes = [];
        _dispositionLocationCodes = [];
        _dispositionContextProblem = null;

        var lotId = nonconformance.LotId
            ?? _inspections.FirstOrDefault(inspection => inspection.Id == nonconformance.InspectionId)?.LotId;

        if (lotId is null)
        {
            _loadingDispositionContext = false;
            return;
        }

        _loadingDispositionContext = true;

        var balances = await Api.GetAllAsync<StockBalanceRow>(
            $"stock-balances?legalEntityId={nonconformance.LegalEntityId}&itemId={nonconformance.ItemId}");

        if (_dispositionNonconformance?.Id != nonconformance.Id)
        {
            return;
        }

        if (!balances.Ok || balances.Value is null)
        {
            _dispositionContextProblem = UiText.T("Stock context unavailable.");
            _loadingDispositionContext = false;
            return;
        }

        var stockRows = balances.Value;
        var warehouseCodes = new Dictionary<Guid, string>();
        var locationCodes = new Dictionary<Guid, string>();
        var warehouses = await Api.GetAllAsync<Warehouse>(
            $"warehouses?legalEntityId={nonconformance.LegalEntityId}");

        if (warehouses.Ok && warehouses.Value is not null)
        {
            warehouseCodes = warehouses.Value.ToDictionary(warehouse => warehouse.Id, warehouse => warehouse.Code);
        }

        foreach (var warehouseId in stockRows.Select(row => row.WarehouseId).Distinct())
        {
            var locations = await Api.GetAllAsync<StorageLocation>(
                $"warehouses/{warehouseId}/storage-locations");

            if (locations.Ok && locations.Value is not null)
            {
                foreach (var location in locations.Value)
                {
                    locationCodes[location.Id] = location.Code;
                }
            }
        }

        if (_dispositionNonconformance?.Id != nonconformance.Id)
        {
            return;
        }

        _dispositionStockRows = stockRows;
        _dispositionWarehouseCodes = warehouseCodes;
        _dispositionLocationCodes = locationCodes;
        _loadingDispositionContext = false;
    }

    private IReadOnlyList<string> DispositionContextLines()
    {
        if (_dispositionNonconformance is not { } nonconformance)
        {
            return [];
        }

        var lotId = nonconformance.LotId
            ?? _inspections.FirstOrDefault(inspection => inspection.Id == nonconformance.InspectionId)?.LotId;

        if (lotId is not { } id)
        {
            return [UiText.T("No lot recorded")];
        }

        var matching = _dispositionStockRows
            .Where(balance => balance.ItemId == nonconformance.ItemId && balance.LotId == id)
            .OrderBy(balance => balance.WarehouseId)
            .ThenBy(balance => balance.StorageLocationId)
            .ThenBy(balance => balance.StockStatus, StringComparer.Ordinal)
            .ToList();

        var lotLabel = _lots.FirstOrDefault(lot => lot.Id == id)?.Code ?? QualitySupport.ShortId(id);

        if (matching.Count == 0)
        {
            return [UiText.T("Lot {0} · no stock on hand", lotLabel)];
        }

        return matching
            .Select(balance =>
            {
                var warehouse = _dispositionWarehouseCodes.GetValueOrDefault(balance.WarehouseId)
                    ?? QualitySupport.ShortId(balance.WarehouseId);
                var location = _dispositionLocationCodes.GetValueOrDefault(balance.StorageLocationId)
                    ?? QualitySupport.ShortId(balance.StorageLocationId);
                return UiText.T(
                    "{0} · {1} · {2} · {3} · on hand {4}",
                    lotLabel,
                    warehouse,
                    location,
                    Display.Label(balance.StockStatus),
                    Display.Quantity(balance.Quantity));
            })
            .ToList();
    }

    private void DispositionDecisionChanged()
    {
        _actionProblem = null;

        if (_dispositionDecision != "rework")
        {
            _dispositionRework = false;
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (string.IsNullOrWhiteSpace(_reworkPlannedStart))
        {
            _reworkPlannedStart = today;
        }

        if (string.IsNullOrWhiteSpace(_reworkPlannedFinish))
        {
            _reworkPlannedFinish = today;
        }

        _reworkFacilityId ??= _facilities.FirstOrDefault()?.Id;
    }

    private void CancelDisposition()
    {
        _dispositionNonconformance = null;
        _dispositionStockRows = [];
        _dispositionWarehouseCodes = [];
        _dispositionLocationCodes = [];
        _dispositionContextProblem = null;
        _loadingDispositionContext = false;
        _dispositionRework = false;
        _reworkPlannedStart = "";
        _reworkPlannedFinish = "";
        _reworkFacilityId = null;
    }

    private IReadOnlyList<Nonconformance> SuccessorOptions(Nonconformance nonconformance) =>
        _nonconformances
            .Where(candidate => candidate.Id != nonconformance.Id
                && candidate.Status == "open"
                && !candidate.IsVoided
                && candidate.LegalEntityId == nonconformance.LegalEntityId)
            .OrderBy(candidate => candidate.NonconformanceNumber, StringComparer.Ordinal)
            .ToArray();

    private void StartEdit(Nonconformance nonconformance)
    {
        _actionProblem = null;
        _selectedNonconformance = null;
        _dispositionNonconformance = null;
        _correctingNonconformance = null;
        _voidingNonconformance = null;
        _editingNonconformance = nonconformance;
        _editSeverity = nonconformance.Severity;
        _editSupplierId = nonconformance.SupplierId;
        _editPurchaseOrderId = nonconformance.PurchaseOrderId;
        _editOwnerId = nonconformance.OwnerId;
        _editDueDate = nonconformance.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        _editContainment = nonconformance.Containment ?? "";
    }

    private void CancelEdit()
    {
        _editingNonconformance = null;
        _editSeverity = "major";
        _editSupplierId = null;
        _editPurchaseOrderId = null;
        _editOwnerId = null;
        _editDueDate = "";
        _editContainment = "";
    }

    private void EditPurchaseOrderChanged()
    {
        _actionProblem = null;

        if (_editPurchaseOrderId is { } purchaseOrderId)
        {
            var purchaseOrder = _purchaseOrders.FirstOrDefault(x => x.Id == purchaseOrderId);

            if (purchaseOrder is not null)
            {
                _editSupplierId = purchaseOrder.SupplierId;
            }
        }
    }

    private void EditSupplierChanged()
    {
        _actionProblem = null;

        if (_editPurchaseOrderId is { } purchaseOrderId
            && _editSupplierId != _purchaseOrders.FirstOrDefault(x => x.Id == purchaseOrderId)?.SupplierId)
        {
            _editPurchaseOrderId = null;
        }
    }

    private async Task UpdateNonconformanceAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_editingNonconformance is not { } nonconformance)
        {
            return;
        }

        DateOnly? dueDate = null;

        if (!string.IsNullOrWhiteSpace(_editDueDate))
        {
            if (!QualitySupport.TryDate(_editDueDate, out var parsedDueDate))
            {
                _actionProblem = QualitySupport.Missing("dueDate", UiText.T("Enter the due date as yyyy-MM-dd."));
                return;
            }

            dueDate = parsedDueDate;
        }

        var containment = string.IsNullOrWhiteSpace(_editContainment) ? null : _editContainment.Trim();

        if (containment is not null && containment.Length > 1024)
        {
            _actionProblem = QualitySupport.Missing("containment", UiText.T("Containment may not exceed 1024 characters."));
            return;
        }

        _busy = true;
        var result = await Api.PutAsync<Nonconformance>(
            $"nonconformances/{nonconformance.Id}",
            new
            {
                severity = _editSeverity,
                supplierId = _editSupplierId ?? Guid.Empty,
                purchaseOrderId = _editPurchaseOrderId ?? Guid.Empty,
                ownerId = _editOwnerId,
                dueDate,
                containment
            },
            ifMatch: nonconformance.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Nonconformance {0} updated.", result.Value.NonconformanceNumber);
        CancelEdit();
        await LoadAsync();
    }

    private void StartVoid(Nonconformance nonconformance)
    {
        _actionProblem = null;
        _selectedNonconformance = null;
        _dispositionNonconformance = null;
        _correctingNonconformance = null;
        _voidReason = "";
        _voidingNonconformance = nonconformance;
    }

    private void CancelVoid()
    {
        _voidingNonconformance = null;
        _voidReason = "";
    }

    private async Task VoidNonconformanceAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_voidingNonconformance is not { } nonconformance)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_voidReason))
        {
            _actionProblem = QualitySupport.Missing("reason", UiText.T("Enter a void reason."));
            return;
        }

        if (_voidReason.Trim().Length > 512)
        {
            _actionProblem = QualitySupport.Missing("reason", UiText.T("The void reason may not exceed 512 characters."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<Nonconformance>(
            $"nonconformances/{nonconformance.Id}/void",
            new { reason = _voidReason.Trim() },
            ifMatch: nonconformance.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Nonconformance {0} voided and closed.", nonconformance.NonconformanceNumber);
        CancelVoid();
        await LoadAsync();
    }

    private void StartCorrection(Nonconformance nonconformance)
    {
        _actionProblem = null;
        _selectedNonconformance = null;
        _dispositionNonconformance = null;
        _editingNonconformance = null;
        _voidingNonconformance = null;
        _voidReason = "";
        _dispositionStockRows = [];
        _dispositionWarehouseCodes = [];
        _dispositionLocationCodes = [];
        _dispositionContextProblem = null;
        _loadingDispositionContext = false;
        _correctingNonconformance = nonconformance;
        _correctionReasonCode = "";
        _correctionSuccessorId = null;
    }

    private void CancelCorrection()
    {
        _correctingNonconformance = null;
        _correctionReasonCode = "";
        _correctionSuccessorId = null;
    }

    private async Task CorrectNonconformanceAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_correctingNonconformance is not { } nonconformance)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_correctionReasonCode)
            || !ActiveReasonCodes.Any(reason => string.Equals(reason.Code, _correctionReasonCode, StringComparison.OrdinalIgnoreCase)))
        {
            _actionProblem = QualitySupport.Missing("reasonCode", UiText.T("Choose an active correction reason code."));
            return;
        }

        if (_correctionSuccessorId is { } successorId
            && !SuccessorOptions(nonconformance).Any(candidate => candidate.Id == successorId))
        {
            _actionProblem = QualitySupport.Missing("successorNonconformanceId", UiText.T("Choose an open successor nonconformance."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<Nonconformance>(
            $"nonconformances/{nonconformance.Id}/correct",
            new
            {
                reasonCode = _correctionReasonCode.Trim(),
                successorNonconformanceId = _correctionSuccessorId
            },
            ifMatch: nonconformance.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Nonconformance {0} corrected and closed.", nonconformance.NonconformanceNumber);
        CancelCorrection();
        await LoadAsync();
    }

    private async Task CreateDispositionAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_dispositionNonconformance is not { } nonconformance)
        {
            return;
        }

        if (!QualitySupport.TryPositive(_dispositionQuantity, out _))
        {
            _actionProblem = QualitySupport.Missing("quantity", UiText.T("Enter a quantity greater than zero."));
            return;
        }

        var createReworkOrder = _dispositionDecision == "rework" && _dispositionRework;
        DateOnly reworkStart = default;
        DateOnly reworkFinish = default;

        if (createReworkOrder)
        {
            if (!DateOnly.TryParse(_reworkPlannedStart, CultureInfo.InvariantCulture, DateTimeStyles.None, out reworkStart)
                || !DateOnly.TryParse(_reworkPlannedFinish, CultureInfo.InvariantCulture, DateTimeStyles.None, out reworkFinish)
                || reworkStart > reworkFinish)
            {
                _actionProblem = QualitySupport.Missing("plannedStart", UiText.T("Enter rework planned start and finish dates with finish on or after start."));
                return;
            }
        }

        var idempotencyKey = createReworkOrder
            ? $"web-disposition:{nonconformance.Id}:{nonconformance.Version}:{_dispositionDecision}:{_dispositionQuantity}:rework:{reworkStart:yyyy-MM-dd}:{reworkFinish:yyyy-MM-dd}:{_reworkFacilityId?.ToString("N") ?? "default"}"
            : $"web-disposition:{nonconformance.Id}:{nonconformance.Version}:{_dispositionDecision}:{_dispositionQuantity}";
        object payload = createReworkOrder
            ? new
            {
                decision = _dispositionDecision,
                quantity = new { value = _dispositionQuantity, uom = nonconformance.RemainingQuantity.Uom },
                appliesToStockStatus = TargetStatus(_dispositionDecision),
                reworkProductionOrder = new
                {
                    plannedStart = reworkStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    plannedFinish = reworkFinish.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    facilityId = _reworkFacilityId,
                    outputItemId = nonconformance.ItemId,
                    quantity = new { value = _dispositionQuantity, uom = nonconformance.RemainingQuantity.Uom }
                }
            }
            : new
            {
                decision = _dispositionDecision,
                quantity = new { value = _dispositionQuantity, uom = nonconformance.RemainingQuantity.Uom },
                appliesToStockStatus = TargetStatus(_dispositionDecision)
            };

        _busy = true;
        var result = await Api.PostAsync<Disposition>(
            $"nonconformances/{nonconformance.Id}/dispositions",
            payload,
            idempotencyKey: idempotencyKey,
            ifMatch: nonconformance.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _createdReworkOrder = result.Value.ReworkProductionOrderId is { } reworkOrderId
            ? (reworkOrderId, result.Value.ReworkProductionOrderNumber ?? "", nonconformance.LegalEntityId)
            : null;
        _success = result.Value.ReworkProductionOrderNumber is { Length: > 0 } orderNumber
            ? UiText.T("Disposition recorded on {0} · rework order {1} created.", nonconformance.NonconformanceNumber, orderNumber)
            : UiText.T("Disposition recorded on {0}.", nonconformance.NonconformanceNumber);
        _dispositionNonconformance = null;
        _selectedNonconformance = null;
        await LoadAsync();
    }

    private List<(string Status, int Count)> NonconformanceStatusGroups =>
        _nonconformances.GroupBy(nonconformance => nonconformance.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<Nonconformance> FilteredNonconformances
    {
        get
        {
            IEnumerable<Nonconformance> scoped = _nonconformanceStatusFilter is { } status
                ? _nonconformances.Where(nonconformance => nonconformance.Status == status)
                : _nonconformances;

            if (Guid.TryParse(_nonconformanceSupplierFilter, out var supplierFilter))
            {
                scoped = scoped.Where(nonconformance => nonconformance.SupplierId == supplierFilter);
            }

            if (Guid.TryParse(_nonconformancePurchaseOrderFilter, out var purchaseOrderFilter))
            {
                scoped = scoped.Where(nonconformance => nonconformance.PurchaseOrderId == purchaseOrderFilter);
            }

            var query = _nonconformanceFilter.Trim();
            return query.Length == 0
                ? scoped.ToList()
                : scoped.Where(nonconformance => MatchesNonconformance(nonconformance, query)).ToList();
        }
    }

    private bool MatchesNonconformance(Nonconformance nonconformance, string query) =>
        nonconformance.NonconformanceNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || QualitySupport.ItemLabel(_items, nonconformance.ItemId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || QualitySupport.InspectionNumber(_inspections, nonconformance.InspectionId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || QualitySupport.LotLabel(_lots, nonconformance.LotId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Quantity(nonconformance.QuantityAffected).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Quantity(nonconformance.RemainingQuantity).Contains(query, StringComparison.OrdinalIgnoreCase)
        || nonconformance.ReasonCode.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(nonconformance.Severity).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(nonconformance.SourceType).Contains(query, StringComparison.OrdinalIgnoreCase)
        || SupplierLabel(nonconformance).Contains(query, StringComparison.OrdinalIgnoreCase)
        || PurchaseOrderLabel(nonconformance).Contains(query, StringComparison.OrdinalIgnoreCase)
        || OwnerLabel(nonconformance.OwnerId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || (nonconformance.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || (nonconformance.Containment?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || (nonconformance.VoidReason?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || Display.Label(nonconformance.Status).Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string TargetStatus(string decision) => decision switch
    {
        "accept" => "available",
        "scrap" => "scrap",
        _ => "blocked"
    };
}
