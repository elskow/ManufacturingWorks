using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;
public sealed record StockAvailabilityRow(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string? LotCode,
    DateTimeOffset? LotExpiresAt,
    string? SerialCode,
    QuantityValue OnHand,
    QuantityValue Reserved,
    QuantityValue QualityHeld,
    QuantityValue Blocked,
    QuantityValue InTransit,
    QuantityValue Available,
    string Ownership,
    Guid? OwnerPartyId);

public sealed record LotView(Guid Id, Guid ItemId, string Code, DateTimeOffset? ExpiresAt);

public sealed record SerialView(Guid Id, Guid ItemId, string Code, Guid? LotId, DateTimeOffset CreatedAt);

public sealed record StockBalanceRow(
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
    QuantityValue Quantity,
    MoneyValue UnitCost,
    MoneyValue Value,
    string Ownership,
    Guid? OwnerPartyId);

public sealed record StockLedgerEntry(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue Quantity,
    MoneyValue UnitCost,
    MoneyValue Value,
    DocumentRef Source,
    DateTimeOffset OccurredAt,
    Guid ActorUserId,
    string? ActorEmail,
    Guid EventId,
    Guid? ReversalOf,
    string Ownership,
    Guid? OwnerPartyId);

public sealed record StockPostingStatus(
    Guid PostingId,
    Guid LegalEntityId,
    string DocumentNumber,
    string SourceModule,
    string SourceType,
    Guid SourceId,
    string AccountingStatus,
    Guid? JournalEntryId,
    string? JournalEntryNumber,
    string? AccountingCode,
    DateTimeOffset PostedAt,
    decimal VarianceValue = 0m,
    string? VarianceEventType = null,
    string VarianceAccountingStatus = "not_applicable",
    Guid? VarianceJournalEntryId = null,
    string? VarianceJournalEntryNumber = null,
    string? VarianceAccountingCode = null);

public sealed record PutawaySuggestionRow(Guid StorageLocationId, string Code, string? Zone, int PutawayPriority, decimal CurrentQuantity, decimal? CapacityQuantity, bool IsDefault);

public sealed record PutawaySuggestion(Guid WarehouseId, IReadOnlyList<PutawaySuggestionRow> Suggestions);

public sealed record PickTaskLine(Guid Id, int LineNumber, Guid StorageLocationId, Guid? LotId, Guid? SerialId, QuantityValue Quantity, QuantityValue? PickedQuantity);

public sealed record PickTask(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid ItemId,
    QuantityValue Quantity,
    string Status,
    Guid? StockPostingId,
    string? CancelReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    int Version,
    IReadOnlyList<PickTaskLine> Lines);

public sealed record InventorySettings(
    Guid LegalEntityId,
    int TransitTimeoutDays,
    int ReservationExpiryDays,
    string ValuationMethod,
    int Version,
    DateTimeOffset? UpdatedAt);

public sealed record InventoryStandardCost(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string Uom,
    MoneyValue UnitCost,
    int Version,
    DateTimeOffset UpdatedAt,
    bool RevaluationPending);

public sealed record InventoryCostLayer(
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
    QuantityValue OriginalQuantity,
    QuantityValue RemainingQuantity,
    MoneyValue UnitCost,
    MoneyValue OriginalValue,
    MoneyValue RemainingValue,
    DateTimeOffset ReceivedAt,
    DateTimeOffset CreatedAt,
    int AgeDays,
    int Version);

public sealed record StockTransfer(
    Guid Id,
    string Reference,
    Guid LegalEntityId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue Quantity,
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

public sealed record StockAdjustment(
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
    QuantityValue QuantityDelta,
    MoneyValue ValueDelta,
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

public sealed record Reservation(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue Quantity,
    QuantityValue ReleasedQuantity,
    QuantityValue ConsumedQuantity,
    QuantityValue OpenQuantity,
    string Status,
    DocumentRef DemandRef,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    int Version,
    string Ownership,
    Guid? OwnerPartyId);

public sealed record ReservationDemand(
    Guid LegalEntityId,
    string Module,
    string DocumentType,
    Guid DocumentId,
    string DocumentNumber,
    string Status);


public sealed record Disposition(
    Guid Id,
    Guid NonconformanceId,
    Guid? InspectionId,
    string Decision,
    QuantityValue Quantity,
    string AppliesToStockStatus,
    Guid DecidedBy,
    DateTimeOffset DecidedAt,
    IReadOnlyList<DocumentRef> MovementReferences,
    Guid? ReworkProductionOrderId = null,
    string? ReworkProductionOrderNumber = null);

public sealed record CycleCount(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid StorageLocationId,
    string Status,
    Guid? ApprovalInstanceId,
    DateTimeOffset CountedAt,
    IReadOnlyList<CycleCountLine> Lines,
    int Version);

public sealed record CycleCountLine(
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue ProjectedQuantity,
    QuantityValue CountedQuantity,
    QuantityValue DifferenceQuantity,
    Guid? AdjustmentId,
    string Ownership,
    Guid? OwnerPartyId);

public sealed record LotGenealogyNode(
    Guid LotId,
    Guid ItemId,
    Guid LegalEntityId,
    QuantityValue Quantity,
    Guid? ProductionOrderId,
    Guid? DeliveryId,
    DateTimeOffset OccurredAt);

public sealed record LotGenealogyEdge(
    Guid FromLotId,
    Guid ToLotId,
    QuantityValue Quantity,
    Guid? ProductionOrderId,
    Guid? DeliveryId,
    DateTimeOffset OccurredAt);

public sealed record LotGenealogyGraph(
    DateTimeOffset AsOf,
    IReadOnlyList<LotGenealogyNode> Nodes,
    IReadOnlyList<LotGenealogyEdge> Edges,
    int BoundaryRows);

public sealed record StockReconciliationBalanceRow(
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue LedgerQuantity,
    QuantityValue BalanceQuantity,
    QuantityValue QuantityDifference,
    MoneyValue LedgerValue,
    MoneyValue BalanceValue,
    MoneyValue ValueDifference,
    bool Matches);

public sealed record StockReconciliationValuationRow(
    Guid ItemId,
    QuantityValue LedgerQuantity,
    QuantityValue ValuationQuantity,
    QuantityValue QuantityDifference,
    MoneyValue LedgerValue,
    MoneyValue ValuationValue,
    MoneyValue ValueDifference,
    bool Matches);

public sealed record StockReconciliationLayerRow(
    Guid ItemId,
    QuantityValue LayerQuantity,
    QuantityValue ValuationQuantity,
    QuantityValue QuantityDifference,
    MoneyValue LayerValue,
    MoneyValue ValuationValue,
    MoneyValue ValueDifference,
    bool Matches,
    string Ownership,
    Guid? OwnerPartyId);

public sealed record StockReconciliation(
    Guid LegalEntityId,
    DateTimeOffset GeneratedAt,
    bool Balanced,
    int DiscrepancyCount,
    IReadOnlyList<StockReconciliationBalanceRow> Balances,
    IReadOnlyList<StockReconciliationValuationRow> Valuations,
    IReadOnlyList<StockReconciliationLayerRow> Layers);

