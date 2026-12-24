using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory;

public partial class TransferPlayground : IDisposable
{
    [SupplyParameterFromQuery(Name = "entity")] public Guid? EntityPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    private bool _loading = true;
    private bool _busy;
    private bool _refreshing;
    private bool _accessDenied;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _toast;
    private CancellationTokenSource? _toastExpiry;

    private IReadOnlyList<LegalEntity> _entities = [];
    private Guid? _entityId;
    private IReadOnlyList<Warehouse> _warehouses = [];
    private readonly Dictionary<Guid, IReadOnlyList<StorageLocation>> _locations = [];
    private Dictionary<Guid, Item> _items = [];
    private Dictionary<Guid, string> _lotCodes = [];
    private List<StockBalanceRow> _balances = [];
    private List<BusinessPartner> _consignmentPartners = [];
    private bool _consignmentAvailable;
    private string _ownershipFilter = "owned";
    private Guid? _ownerPartyFilterId;
    private string _search = "";

    private TransferChip? _dragChip;
    private string? _hoveredColumn;
    private string? _hoveredStatus;
    private TransferDialog? _dialog;
    private StatusDialog? _statusDialog;
    private string _statusQuantity = "";
    private string _statusReason = "";
    private string? _statusError;
    private string _dialogQuantity = "";
    private string? _dialogError;
    private string? _transferDialogKey;
    private string? _statusDialogKey;

    private bool CanTransfer => Session.HasPermission("inventory.transfer.manage");

    private bool CanPostStock => Session.HasPermission("inventory.stock.post");

    private static readonly StatusLane[] StatusLanes =
    [
        new("available", "Available", "done"),
        new("quality_hold", "Quality hold", "work"),
        new("blocked", "Blocked", "draft"),
        new("scrap", "Scrap", "ended")
    ];

    private static readonly Dictionary<string, string[]> StatusTransitions = new(StringComparer.Ordinal)
    {
        ["quality_hold"] = ["available", "blocked", "scrap"],
        ["available"] = ["quality_hold", "blocked", "scrap"],
        ["blocked"] = ["available", "quality_hold", "scrap"],
        ["in_transit"] = [],
        ["scrap"] = []
    };

    private IReadOnlyList<LocationColumn> Columns
    {
        get
        {
            var columns = new List<LocationColumn>();

            foreach (var warehouse in _warehouses.OrderBy(warehouse => warehouse.Code, StringComparer.Ordinal))
            {
                if (!_locations.TryGetValue(warehouse.Id, out var locations))
                {
                    continue;
                }

                foreach (var location in locations
                             .Where(location => location.Status == "active")
                             .OrderBy(location => location.Code, StringComparer.Ordinal))
                {
                    columns.Add(new LocationColumn(
                        $"{warehouse.Id}:{location.Id}",
                        warehouse.Id,
                        location.Id,
                        warehouse.Code,
                        location.Code,
                        location.Name));
                }
            }

            return columns;
        }
    }

    private IReadOnlyList<TransferChip> Chips
    {
        get
        {
            var query = _search.Trim();

            return _balances
                .Where(balance => balance.Quantity.Amount > 0)
                .Select(ToChip)
                .Where(chip => query.Length == 0
                    || chip.ItemLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || chip.ItemCode.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (chip.LotCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToArray();
        }
    }

    private IReadOnlyList<LocationColumn> DisplayedColumns =>
        _dragChip is not null
            ? Columns
            : Columns.Where(column => ChipsFor(column).Count > 0).ToArray();

    private IReadOnlyList<TransferChip> ChipsFor(LocationColumn column) =>
        Chips.Where(chip => chip.ColumnKey == column.Key).ToArray();

    private int AvailableCount => Chips.Count(chip => chip.CanMove);

    private bool CanUseConsignment => _consignmentAvailable && _consignmentPartners.Count > 0;

    private IReadOnlyList<BusinessPartner> ConsignmentPartners => _consignmentPartners;

    private string EffectiveOwnership => CanUseConsignment && _ownershipFilter == "consignment" ? "consignment" : "owned";

    private Guid? EffectiveOwnerPartyId => EffectiveOwnership == "consignment"
        ? _ownerPartyFilterId ?? _consignmentPartners.FirstOrDefault()?.Id
        : null;

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        if (!CanTransfer)
        {
            _accessDenied = true;
            _loading = false;
            return;
        }

        await LoadReferenceAsync();

        _entityId = EntityPreselect is { } preselect && _entities.Any(entity => entity.Id == preselect)
            ? preselect
            : await Scope.ResolveAsync(_entities);
        Scope.Remember(_entityId);
        await LoadEntityAsync();
        _loading = false;
    }

    private async Task LoadReferenceAsync()
    {
        _pageProblem = null;

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value
            .Where(entity => entity.Status == "active")
            .OrderBy(entity => entity.Code, StringComparer.Ordinal)
            .ToArray();

        var items = await Api.GetAllAsync<Item>("items");

        if (items.Ok && items.Value is not null)
        {
            _items = items.Value.ToDictionary(item => item.Id);
        }

        await LoadConsignmentPartnersAsync();
    }

    private async Task LoadConsignmentPartnersAsync()
    {
        _consignmentPartners = [];
        _consignmentAvailable = false;
        var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");

        if (!partners.Ok || partners.Value is null)
        {
            _ownershipFilter = "owned";
            _ownerPartyFilterId = null;
            return;
        }

        _consignmentPartners = partners.Value
            .Where(partner => partner.IsActive && partner.IsSupplier)
            .OrderBy(partner => partner.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _consignmentAvailable = true;

        if (!CanUseConsignment)
        {
            _ownershipFilter = "owned";
            _ownerPartyFilterId = null;
        }
    }

    private async Task OwnershipChangedAsync()
    {
        if (_refreshing)
        {
            return;
        }

        _actionProblem = null;

        if (!CanUseConsignment)
        {
            _ownershipFilter = "owned";
            _ownerPartyFilterId = null;
        }
        else if (_ownershipFilter == "consignment")
        {
            _ownerPartyFilterId ??= _consignmentPartners[0].Id;
        }
        else
        {
            _ownerPartyFilterId = null;
        }

        _dialog = null;
        _statusDialog = null;
        _refreshing = true;

        try
        {
            await LoadEntityAsync();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task LoadEntityAsync()
    {
        _pageProblem = null;
        _warehouses = [];
        _locations.Clear();
        _balances = [];
        _lotCodes = [];

        if (_entityId is not { } entityId)
        {
            return;
        }

        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={entityId}");

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _pageProblem = warehouses.Problem;
            return;
        }

        _warehouses = warehouses.Value
            .Where(warehouse => warehouse.LegalEntityId == entityId && warehouse.Status == "active")
            .OrderBy(warehouse => warehouse.Code, StringComparer.Ordinal)
            .ToArray();

        foreach (var warehouse in _warehouses)
        {
            var locations = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouse.Id}/storage-locations");

            if (locations.Ok && locations.Value is not null)
            {
                _locations[warehouse.Id] = locations.Value;
            }
        }

        var ownershipQuery = EffectiveOwnership == "consignment"
            ? $"&ownership=consignment&ownerPartyId={EffectiveOwnerPartyId}"
            : "&ownership=owned";
        var balances = await Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={entityId}{ownershipQuery}");

        if (!balances.Ok || balances.Value is null)
        {
            _pageProblem = balances.Problem;
            return;
        }

        _balances = balances.Value;
        await LoadLotCodesAsync();
    }

    private async Task LoadLotCodesAsync()
    {
        var itemIds = _balances
            .Where(balance => balance.LotId is not null)
            .Select(balance => balance.ItemId)
            .Distinct()
            .ToArray();

        foreach (var itemId in itemIds)
        {
            var lots = await Api.GetAllAsync<LotView>($"lots?itemId={itemId}");

            if (!lots.Ok || lots.Value is null)
            {
                continue;
            }

            foreach (var lot in lots.Value)
            {
                _lotCodes[lot.Id] = lot.Code;
            }
        }
    }

    private TransferChip ToChip(StockBalanceRow balance)
    {
        var item = _items.GetValueOrDefault(balance.ItemId);
        var lotCode = balance.LotId is { } lotId ? _lotCodes.GetValueOrDefault(lotId) : null;
        var columnKey = $"{balance.WarehouseId}:{balance.StorageLocationId}";

        return new TransferChip(
            $"{columnKey}:{balance.ItemId}:{balance.LotId}:{balance.SerialId}:{balance.StockStatus}:{balance.Ownership}:{balance.OwnerPartyId}",
            columnKey,
            balance.ItemId,
            balance.WarehouseId,
            balance.StorageLocationId,
            balance.LotId,
            balance.SerialId,
            balance.StockStatus,
            item?.Name ?? item?.Code ?? UiText.T("Item"),
            item?.Code ?? "",
            lotCode,
            balance.LotExpiresAt,
            balance.Quantity.Amount,
            balance.Quantity.Uom,
            balance.StockStatus == "available",
            balance.Ownership,
            balance.OwnerPartyId);
    }

    private string OwnershipLabel(TransferChip chip)
    {
        if (!string.Equals(chip.Ownership, "consignment", StringComparison.OrdinalIgnoreCase))
        {
            return UiText.T("Owned");
        }

        var partner = chip.OwnerPartyId is { } ownerId
            ? _consignmentPartners.FirstOrDefault(candidate => candidate.Id == ownerId)
            : null;

        return partner is null
            ? UiText.T("Consignment")
            : UiText.T("Consignment · {0}", partner.Code);
    }

    private static string OwnershipBadgeClass(string ownership) =>
        Display.BadgeToneClass(string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase) ? "info" : "neutral");

    private void StartDrag(TransferChip chip)
    {
        if ((!chip.CanMove && !HasStatusMoves(chip)) || _busy)
        {
            return;
        }

        _dragChip = chip;
        _hoveredColumn = null;
        _hoveredStatus = null;
    }

    private void EndDrag()
    {
        _dragChip = null;
        _hoveredColumn = null;
        _hoveredStatus = null;
    }

    private void EnterColumn(LocationColumn column)
    {
        if (_dragChip is not null)
        {
            _hoveredColumn = column.Key;
        }
    }

    private void LeaveColumn(LocationColumn column)
    {
        if (string.Equals(_hoveredColumn, column.Key, StringComparison.Ordinal))
        {
            _hoveredColumn = null;
        }
    }

    private bool CanDropOn(LocationColumn column) =>
        _dragChip is { CanMove: true } chip && !string.Equals(chip.ColumnKey, column.Key, StringComparison.Ordinal);

    private string ColumnClass(LocationColumn column)
    {
        if (_dragChip is null)
        {
            return "border-line bg-surface-2";
        }

        if (!CanDropOn(column))
        {
            return "border-line bg-surface-2 opacity-[0.55]";
        }

        return string.Equals(_hoveredColumn, column.Key, StringComparison.Ordinal)
            ? "is-target border-solid border-accent bg-accent-soft shadow-[0_0_0_2px_var(--color-accent)]"
            : "is-target border-dashed border-accent bg-accent-soft";
    }

    private string? DropHint(LocationColumn column) =>
        _dragChip is not null && CanDropOn(column) ? UiText.T("Move {0} here", _dragChip.ItemLabel) : null;

    private void DropOnColumn(LocationColumn column)
    {
        if (_dragChip is not { } chip || !CanDropOn(column))
        {
            EndDrag();
            return;
        }

        EndDrag();
        _dialog = new TransferDialog(chip, column);
        _dialogQuantity = Amount(chip.Quantity);
        _dialogError = null;
        _transferDialogKey = null;
    }

    private string ColumnLabel(string key) =>
        Columns.FirstOrDefault(column => string.Equals(column.Key, key, StringComparison.Ordinal)) is { } column
            ? $"{column.WarehouseCode} · {column.LocationCode}"
            : UiText.T("the source location");

    private IReadOnlyList<StatusLane> StatusTargets(TransferChip chip) =>
        StatusLanes.Where(lane => CanChangeStatus(chip, lane)).ToArray();

    private bool HasStatusMoves(TransferChip chip) => StatusTargets(chip).Count > 0;

    private bool CanChangeStatus(TransferChip chip, StatusLane lane) =>
        CanPostStock
        && !string.Equals(chip.Status, lane.Key, StringComparison.Ordinal)
        && StatusTransitions.GetValueOrDefault(chip.Status, []).Contains(lane.Key, StringComparer.Ordinal);

    private string StatusLaneClass(StatusLane lane)
    {
        if (_dragChip is null)
        {
            return "border-dashed border-line-strong bg-surface-2";
        }

        if (!CanChangeStatus(_dragChip, lane))
        {
            return "border-dashed border-line-strong bg-surface-2 opacity-[0.55]";
        }

        return string.Equals(_hoveredStatus, lane.Key, StringComparison.Ordinal)
            ? "is-target border-solid border-accent bg-accent-soft shadow-[0_0_0_2px_var(--color-accent)]"
            : "is-target border-dashed border-accent bg-accent-soft";
    }

    private string? StatusDropHint(StatusLane lane) =>
        _dragChip is not null && CanChangeStatus(_dragChip, lane) ? UiText.T("Drop to set {0}", UiText.T(lane.Label).ToLowerInvariant()) : null;

    private void EnterStatus(StatusLane lane)
    {
        if (_dragChip is not null && CanChangeStatus(_dragChip, lane))
        {
            _hoveredStatus = lane.Key;
        }
    }

    private void LeaveStatus(StatusLane lane)
    {
        if (string.Equals(_hoveredStatus, lane.Key, StringComparison.Ordinal))
        {
            _hoveredStatus = null;
        }
    }

    private int StatusCount(StatusLane lane) => Chips.Count(chip => string.Equals(chip.Status, lane.Key, StringComparison.Ordinal));

    private void DropOnStatus(StatusLane lane)
    {
        if (_dragChip is not { } chip || !CanChangeStatus(chip, lane))
        {
            EndDrag();
            return;
        }

        EndDrag();
        OpenStatusDialog(chip, lane);
    }

    private void OpenStatusDialog(TransferChip chip, StatusLane lane)
    {
        if (_busy)
        {
            return;
        }

        _statusDialog = new StatusDialog(chip, lane);
        _statusQuantity = Amount(chip.Quantity);
        _statusReason = $"MANUAL-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
        _statusDialogKey = null;
        _statusError = null;
    }

    private void ChangeStatusFromMenu(TransferChip chip, StatusLane lane)
    {
        if (!CanChangeStatus(chip, lane))
        {
            return;
        }

        OpenStatusDialog(chip, lane);
    }

    private void CloseStatusDialog()
    {
        _statusDialog = null;
        _statusError = null;
        _statusDialogKey = null;
    }

    private async Task ConfirmStatusChangeAsync()
    {
        if (_statusDialog is not { } dialog || _busy)
        {
            return;
        }

        _statusError = null;
        _actionProblem = null;

        if (!TryQuantity(_statusQuantity, out var quantity) || quantity > dialog.Chip.Quantity)
        {
            _statusError = UiText.T("Enter a quantity between 0 and the available {0} {1}.", Display.Number(dialog.Chip.Quantity), dialog.Chip.Uom);
            return;
        }

        var reference = _statusReason.Trim();

        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 64)
        {
            _statusError = UiText.T("Enter a reference of at most 64 characters so the ledger can trace this status change.");
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<System.Text.Json.JsonElement>(
            "stock-dispositions",
            new
            {
                legalEntityId = _entityId,
                itemId = dialog.Chip.ItemId,
                warehouseId = dialog.Chip.WarehouseId,
                storageLocationId = dialog.Chip.StorageLocationId,
                quantity = new { value = Amount(quantity), uom = dialog.Chip.Uom },
                targetStatus = dialog.Target.Key,
                dispositionRef = reference,
                lotId = dialog.Chip.LotId,
                serialId = dialog.Chip.SerialId,
                ownership = dialog.Chip.Ownership,
                ownerPartyId = dialog.Chip.OwnerPartyId
            },
            idempotencyKey: _statusDialogKey ??= NewKey($"stock-status-{dialog.Target.Key}"));
        _busy = false;

        if (!result.Ok)
        {
            _statusError = result.Problem?.Message;
            _actionProblem = result.Problem;
            return;
        }

        var label = dialog.Target.Label;
        CloseStatusDialog();
        await LoadEntityAsync();
        ShowToast(UiText.T("Set {0} {1} of {2} to {3}.", Display.Number(quantity), dialog.Chip.Uom, dialog.Chip.ItemLabel, UiText.T(label).ToLowerInvariant()));
    }

    private IReadOnlyList<LocationColumn> OtherColumns(TransferChip chip) =>
        Columns.Where(column => !string.Equals(column.Key, chip.ColumnKey, StringComparison.Ordinal)).ToArray();

    private void MoveFromMenu(TransferChip chip, LocationColumn column)
    {
        if (!chip.CanMove || _busy)
        {
            return;
        }

        _dialog = new TransferDialog(chip, column);
        _dialogQuantity = Amount(chip.Quantity);
        _dialogError = null;
        _transferDialogKey = null;
    }

    private void CloseDialog()
    {
        _dialog = null;
        _dialogError = null;
        _transferDialogKey = null;
    }

    private async Task ConfirmTransferAsync()
    {
        if (_dialog is not { } dialog || _busy)
        {
            return;
        }

        _dialogError = null;
        _actionProblem = null;

        if (!TryQuantity(_dialogQuantity, out var quantity) || quantity > dialog.Chip.Quantity)
        {
            _dialogError = UiText.T("Enter a quantity between 0 and the available {0} {1}.", Display.Number(dialog.Chip.Quantity), dialog.Chip.Uom);
            return;
        }

        _busy = true;

        var created = await Api.PostAsync<StockTransfer>(
            "stock-transfers",
            new
            {
                legalEntityId = _entityId,
                itemId = dialog.Chip.ItemId,
                quantity = new { value = Amount(quantity), uom = dialog.Chip.Uom },
                fromWarehouseId = dialog.Chip.WarehouseId,
                fromStorageLocationId = dialog.Chip.StorageLocationId,
                toWarehouseId = dialog.Target.WarehouseId,
                toStorageLocationId = dialog.Target.LocationId,
                lotId = dialog.Chip.LotId,
                serialId = dialog.Chip.SerialId,
                fromOwnership = dialog.Chip.Ownership,
                fromOwnerPartyId = dialog.Chip.OwnerPartyId,
                toOwnership = dialog.Chip.Ownership,
                toOwnerPartyId = dialog.Chip.OwnerPartyId
            },
            idempotencyKey: _transferDialogKey ??= NewKey("stock-transfer"));

        _busy = false;

        if (!created.Ok || created.Value is null)
        {
            _dialogError = created.Problem?.Message;
            _actionProblem = created.Problem;
            return;
        }

        var target = dialog.Target;
        var label = $"{target.WarehouseCode} · {target.LocationCode}";
        CloseDialog();
        await LoadEntityAsync();
        ShowToast(UiText.T("Transfer {0} issued. Stock stays in transit until it is received on Transfers for {1}.", created.Value.Reference, label));
    }

    private async Task EntityChangedAsync()
    {
        if (_refreshing)
        {
            return;
        }

        Scope.Remember(_entityId);
        _dialog = null;
        _statusDialog = null;
        _actionProblem = null;
        _refreshing = true;

        try
        {
            await LoadEntityAsync();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }

        _actionProblem = null;
        _refreshing = true;

        try
        {
            await LoadEntityAsync();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ClearSearch() => _search = "";

    private void ShowToast(string message)
    {
        _toast = message;
        _toastExpiry?.Cancel();
        _toastExpiry = new CancellationTokenSource();
        _ = HideToastAsync(_toastExpiry.Token);
    }

    private async Task HideToastAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(7), token);
            await InvokeAsync(() =>
            {
                _toast = null;
                StateHasChanged();
            });
        }
        catch (TaskCanceledException)
        {
            return;
        }
    }

    private void DismissToast()
    {
        _toastExpiry?.Cancel();
        _toast = null;
    }

    private static string Amount(decimal value) => value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    private static bool TryQuantity(string? raw, out decimal value) =>
        decimal.TryParse(raw?.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out value) && value > 0;

    private static string NewKey(string kind) => $"stock-moves:{kind}:{Guid.NewGuid():N}:1";

    private static string CardTone(string status) => status switch
    {
        "available" => "border-l-accent",
        "in_transit" => "border-l-warn",
        "quality_hold" => "border-l-warn",
        "blocked" => "border-l-line-strong",
        _ => "border-l-muted"
    };

    private static string DotTone(string? tone) => tone switch
    {
        "open" => "bg-accent",
        "work" => "bg-warn",
        "done" => "bg-success",
        "ended" => "bg-muted",
        "danger" => "bg-danger",
        _ => "bg-line-strong"
    };

    public void Dispose() => _toastExpiry?.Cancel();

    private sealed record LocationColumn(
        string Key,
        Guid WarehouseId,
        Guid LocationId,
        string WarehouseCode,
        string LocationCode,
        string LocationName);

    private sealed record TransferChip(
        string Key,
        string ColumnKey,
        Guid ItemId,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        string Status,
        string ItemLabel,
        string ItemCode,
        string? LotCode,
        DateTimeOffset? LotExpiresAt,
        decimal Quantity,
        string Uom,
        bool CanMove,
        string Ownership,
        Guid? OwnerPartyId);

    private sealed record TransferDialog(TransferChip Chip, LocationColumn Target);

    private sealed record StatusLane(string Key, string Label, string Tone);

    private sealed record StatusDialog(TransferChip Chip, StatusLane Target);
}
