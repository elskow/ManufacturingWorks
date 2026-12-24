namespace ManufacturingWorks.Inventory;

internal sealed record DocumentRefPayload(
    string? Module,
    string? DocumentType,
    Guid? DocumentId,
    string? DocumentNumber,
    int? Version);

internal sealed record CreateStockTransferRequest(
    Guid LegalEntityId,
    Guid ItemId,
    QuantityPayload? Quantity,
    Guid FromWarehouseId,
    Guid FromStorageLocationId,
    Guid ToWarehouseId,
    Guid ToStorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string? LotCode,
    DateTimeOffset? LotExpiresAt,
    string? SerialCode,
    string? FromOwnership = null,
    Guid? FromOwnerPartyId = null,
    string? ToOwnership = null,
    Guid? ToOwnerPartyId = null);

internal sealed record CreateStockAdjustmentRequest(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    string? StockStatus,
    QuantityPayload? QuantityDelta,
    string? ReasonCode,
    Guid? LotId,
    Guid? SerialId,
    string? LotCode,
    DateTimeOffset? LotExpiresAt,
    string? SerialCode,
    Guid? EvidenceAttachmentId,
    Guid? ReversalOf,
    string? Ownership = null,
    Guid? OwnerPartyId = null);

internal sealed record CreateReservationRequest(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    QuantityPayload? Quantity,
    DocumentRefPayload? DemandRef,
    Guid? LotId,
    Guid? SerialId,
    string? LotCode,
    DateTimeOffset? LotExpiresAt,
    string? SerialCode,
    string? Ownership = null,
    Guid? OwnerPartyId = null);

internal sealed record ReleaseReservationRequest(QuantityPayload? Quantity);

internal sealed record ConsumeReservationRequest(
    Guid WarehouseId,
    Guid StorageLocationId,
    string? Quantity,
    string? Uom,
    DocumentRefPayload? Source);

internal sealed record CreateStockDispositionRequest(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    QuantityPayload? Quantity,
    string? TargetStatus,
    string? DispositionRef,
    Guid? LotId,
    Guid? SerialId,
    Guid? InspectionId = null,
    Guid? NonconformanceId = null,
    string? Ownership = null,
    Guid? OwnerPartyId = null);

internal sealed record InventorySettingsView(
    Guid LegalEntityId,
    int TransitTimeoutDays,
    int ReservationExpiryDays,
    string ValuationMethod,
    int Version,
    DateTimeOffset? UpdatedAt);

internal sealed record InventoryStandardCostView(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    MoneyView UnitCost,
    int Version,
    DateTimeOffset UpdatedAt,
    bool RevaluationPending);

internal sealed record UpdateInventorySettingsRequest(
    Guid LegalEntityId,
    int? TransitTimeoutDays,
    int? ReservationExpiryDays,
    string? ValuationMethod = null);

internal sealed record StockReconciliationView(
    Guid LegalEntityId,
    DateTimeOffset GeneratedAt,
    bool Balanced,
    int DiscrepancyCount,
    IReadOnlyList<StockReconciliationBalanceRow> Balances,
    IReadOnlyList<StockReconciliationValuationRow> Valuations,
    IReadOnlyList<StockReconciliationLayerRow> Layers);

internal sealed record StockReconciliationBalanceRow(
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityView LedgerQuantity,
    QuantityView BalanceQuantity,
    QuantityView QuantityDifference,
    MoneyView LedgerValue,
    MoneyView BalanceValue,
    MoneyView ValueDifference,
    bool Matches,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record StockReconciliationValuationRow(
    Guid ItemId,
    QuantityView LedgerQuantity,
    QuantityView ValuationQuantity,
    QuantityView QuantityDifference,
    MoneyView LedgerValue,
    MoneyView ValuationValue,
    MoneyView ValueDifference,
    bool Matches,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record StockReconciliationLayerRow(
    Guid ItemId,
    QuantityView LayerQuantity,
    QuantityView ValuationQuantity,
    QuantityView QuantityDifference,
    MoneyView LayerValue,
    MoneyView ValuationValue,
    MoneyView ValueDifference,
    bool Matches,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record CreateCycleCountRequest(
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid StorageLocationId,
    DateTimeOffset? CountedAt,
    IReadOnlyList<CycleCountLinePayload>? Lines);

internal sealed record CycleCountLinePayload(
    Guid ItemId,
    string? StockStatus,
    QuantityPayload? CountedQuantity,
    Guid? LotId,
    Guid? SerialId,
    string? LotCode = null,
    DateTimeOffset? LotExpiresAt = null,
    string? SerialCode = null,
    string? Ownership = null,
    Guid? OwnerPartyId = null);

internal sealed record StockBalanceView(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string? LotCode,
    DateTimeOffset? LotExpiresAt,
    string? SerialCode,
    string StockStatus,
    QuantityView Quantity,
    MoneyView UnitCost,
    MoneyView Value,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record StockAvailabilityRowView(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string? LotCode,
    DateTimeOffset? LotExpiresAt,
    string? SerialCode,
    QuantityView OnHand,
    QuantityView Reserved,
    QuantityView QualityHeld,
    QuantityView Blocked,
    QuantityView InTransit,
    QuantityView Available,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record StockLedgerEntryView(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityView Quantity,
    MoneyView UnitCost,
    MoneyView Value,
    DocumentRefView Source,
    DateTimeOffset OccurredAt,
    Guid ActorUserId,
    string? ActorEmail,
    Guid EventId,
    Guid? ReversalOf,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record InventoryCostLayerView(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    Guid WarehouseId,
    Guid? StorageLocationId,
    Guid? LotId,
    string? LotCode,
    Guid? SerialId,
    string? SerialCode,
    string StockStatus,
    string Ownership,
    Guid? OwnerPartyId,
    Guid? SourceLedgerEntryId,
    int? SourceLineNumber,
    QuantityView OriginalQuantity,
    QuantityView RemainingQuantity,
    MoneyView UnitCost,
    MoneyView OriginalValue,
    MoneyView RemainingValue,
    DateTimeOffset ReceivedAt,
    DateTimeOffset CreatedAt,
    int AgeDays,
    int Version);

internal sealed record PutawaySuggestionRowView(
    Guid StorageLocationId,
    string Code,
    string? Zone,
    int PutawayPriority,
    decimal CurrentQuantity,
    decimal? CapacityQuantity,
    bool IsDefault);

internal sealed record PutawaySuggestionView(
    Guid WarehouseId,
    IReadOnlyList<PutawaySuggestionRowView> Suggestions);

internal sealed record PickTaskLineView(
    Guid Id,
    int LineNumber,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    QuantityView Quantity,
    QuantityView? PickedQuantity);

internal sealed record PickTaskView(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid ItemId,
    QuantityView Quantity,
    string Status,
    Guid? StockPostingId,
    string? CancelReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    int Version,
    IReadOnlyList<PickTaskLineView> Lines);

internal sealed record StockTransferView(
    Guid Id,
    string Reference,
    Guid LegalEntityId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityView Quantity,
    string StockStatus,
    Guid FromWarehouseId,
    Guid FromStorageLocationId,
    Guid ToWarehouseId,
    Guid ToStorageLocationId,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ReceivedAt,
    Guid IssueMovementId,
    Guid? ReceiptMovementId,
    int Version,
    string FromOwnership,
    Guid? FromOwnerPartyId,
    string ToOwnership,
    Guid? ToOwnerPartyId);

internal sealed record StockAdjustmentView(
    Guid Id,
    string Number,
    string Status,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityView QuantityDelta,
    MoneyView ValueDelta,
    string ReasonCode,
    Guid? EvidenceAttachmentId,
    Guid? ApprovalInstanceId,
    Guid? ReversalOf,
    DateTimeOffset? PostedAt,
    Guid ActorUserId,
    Guid MovementId,
    int Version,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record ReservationDemandView(
    Guid LegalEntityId,
    string Module,
    string DocumentType,
    Guid DocumentId,
    string DocumentNumber,
    string Status,
    bool Reservable);

internal sealed record ReservationView(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    QuantityView Quantity,
    QuantityView ReleasedQuantity,
    QuantityView ConsumedQuantity,
    QuantityView OpenQuantity,
    string Status,
    string? ReleaseReason,
    string? ReleasedBy,
    DocumentRefView DemandRef,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    int Version,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record CycleCountView(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid StorageLocationId,
    string Status,
    Guid? ApprovalInstanceId,
    DateTimeOffset CountedAt,
    IReadOnlyList<CycleCountLineView> Lines,
    int Version);

internal sealed record CycleCountLineView(
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityView ProjectedQuantity,
    QuantityView CountedQuantity,
    QuantityView DifferenceQuantity,
    Guid? AdjustmentId,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record StockDispositionView(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    QuantityView Quantity,
    string PriorStatus,
    string NewStatus,
    string DispositionRef,
    DateTimeOffset OccurredAt,
    Guid ActorUserId,
    Guid EventId,
    string Ownership,
    Guid? OwnerPartyId);

internal sealed record LotGenealogyNodeView(
    Guid LotId,
    Guid ItemId,
    Guid LegalEntityId,
    QuantityView Quantity,
    Guid? ProductionOrderId,
    Guid? DeliveryId,
    DateTimeOffset OccurredAt);

internal sealed record LotGenealogyEdgeView(
    Guid FromLotId,
    Guid ToLotId,
    QuantityView Quantity,
    Guid? ProductionOrderId,
    Guid? DeliveryId,
    DateTimeOffset OccurredAt);

internal sealed record LotGenealogyGraphView(
    DateTimeOffset AsOf,
    IReadOnlyList<LotGenealogyNodeView> Nodes,
    IReadOnlyList<LotGenealogyEdgeView> Edges,
    int BoundaryRows);
