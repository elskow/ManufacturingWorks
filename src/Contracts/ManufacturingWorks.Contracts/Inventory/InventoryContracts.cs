using ManufacturingWorks.Contracts.Quality;

namespace ManufacturingWorks.Contracts.Inventory;

public static class StockStatuses
{
    public const string Available = "available";
    public const string QualityHold = "quality_hold";
    public const string Blocked = "blocked";
    public const string InTransit = "in_transit";
    public const string Scrap = "scrap";
}

public sealed record StockPostingAccountingStatus(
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

public sealed record StockAvailabilityQuery(
    Guid LegalEntityId,
    Guid ItemId,
    Guid? WarehouseId = null,
    Guid? StorageLocationId = null,
    Guid? LotId = null,
    Guid? SerialId = null,
    string? Ownership = null,
    Guid? OwnerPartyId = null,
    string? StockStatus = null);

public sealed record StockAvailability(
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    decimal OnHand,
    decimal Reserved,
    decimal QualityHeld,
    decimal Blocked,
    decimal InTransit,
    decimal Available,
    string Uom,
    string Ownership = "owned",
    Guid? OwnerPartyId = null,
    DateTimeOffset? LotExpiresAt = null);

public interface IStockAvailabilityReader
{
    Task<IReadOnlyList<StockAvailability>> Get(
        StockAvailabilityQuery query,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<StockAvailability>> GetMany(
        Guid legalEntityId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken);
}

public interface IItemStockMovementReader
{
    Task<bool> HasAny(Guid tenantId, Guid itemId, CancellationToken cancellationToken);
}

public sealed record ReservationRequest(
    string IdempotencyKey,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    decimal Quantity,
    string Uom,
    DocumentReference Demand,
    DateTimeOffset ExpiresAt,
    Guid? LotId = null,
    Guid? SerialId = null,
    string? Ownership = null,
    Guid? OwnerPartyId = null);

public sealed record Reservation(
    Guid ReservationId,
    decimal Quantity,
    string Uom,
    DateTimeOffset ExpiresAt);

public sealed record ReservationDemandDocument(
    Guid LegalEntityId,
    string Module,
    string DocumentType,
    Guid DocumentId,
    string DocumentNumber,
    string Status,
    bool Reservable);

public sealed record ReservationDetail(
    Guid ReservationId,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    decimal ReservedQuantity,
    decimal ReleasedQuantity,
    decimal ConsumedQuantity,
    decimal RemainingQuantity,
    string Uom,
    DocumentReference Demand,
    string Status,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    int Version,
    string Ownership = "owned",
    Guid? OwnerPartyId = null);

public interface IReserveDemandSource
{
    string Module { get; }

    Task<IReadOnlyList<ReservationDemandDocument>> Search(
        Guid tenantId,
        Guid legalEntityId,
        string? query,
        int limit,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, ReservationDemandDocument>> Find(
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken);
}

public sealed record ReservationOutcome(
    Reservation? Reservation,
    string? RejectionCode);

public interface IStockReservations
{
    Task<Reservation> Reserve(ReservationRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyList<ReservationOutcome>> ReserveMany(
        IReadOnlyList<ReservationRequest> requests,
        CancellationToken cancellationToken);

    Task Release(Guid reservationId, CancellationToken cancellationToken);

    Task ReleaseQuantity(
        Guid reservationId,
        decimal quantity,
        string uom,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ReservationDetail>> GetActiveByDemand(
        Guid tenantId,
        DocumentReference demand,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ReservationDetail>> GetActiveByDemands(
        Guid tenantId,
        IReadOnlyList<DocumentReference> demands,
        CancellationToken cancellationToken);
}

public sealed record LotConsumption(
    Guid LotId,
    decimal Quantity,
    string? Uom = null);

public sealed record StockMovementLine(
    Guid ItemId,
    decimal Quantity,
    string Uom,
    Guid WarehouseId,
    Guid? StorageLocationId = null,
    decimal? UnitCost = null,
    Guid? LotId = null,
    Guid? SerialId = null,
    IReadOnlyList<LotConsumption>? LotConsumptions = null,
    string? LotCode = null,
    DateTimeOffset? LotExpiresAt = null,
    string? SerialCode = null,
    Guid? ReservationId = null,
    decimal? RejectedQuantity = null,
    decimal? LandedCostAmount = null,
    string? Ownership = null,
    Guid? OwnerPartyId = null);

public sealed record StockMovementRequest(
    string IdempotencyKey,
    Guid LegalEntityId,
    DocumentReference Source,
    IReadOnlyList<StockMovementLine> Lines,
    string? DocumentNumber = null);

public sealed record StockMovementResultLine(
    int LineIndex,
    Guid ItemId,
    decimal AcceptedQuantity,
    decimal RejectedQuantity,
    string StockStatus,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    Guid? ReservationId,
    string? DispositionReference = null,
    decimal? UnitCost = null);

public sealed record StockMovement(
    Guid PostingId,
    string DocumentNumber,
    IReadOnlyList<Guid> LedgerEntryIds,
    decimal TotalValue,
    string Currency,
    IReadOnlyList<Guid> StorageLocationIds,
    IReadOnlyList<StockMovementResultLine> Lines);

public interface IStockMovementPostings
{
    Task<StockMovement> PostGoodsReceipt(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostGoodsReceiptReversal(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostGoodsIssue(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostProductionOutput(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostProductionIssue(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostProductionReturn(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostSalesReturnReceipt(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostPurchaseReturnIssue(StockMovementRequest request, CancellationToken cancellationToken);

    Task<decimal?> GetPostingTotalValueAsync(
        Guid tenantId,
        Guid legalEntityId,
        Guid postingId,
        CancellationToken cancellationToken);
}

public sealed record LotReference(Guid Id, Guid ItemId, string Code, DateTimeOffset? ExpiresAt);

public sealed record SerialReference(Guid Id, Guid ItemId, string Code, Guid? LotId);

public interface ITrackingDirectory
{
    Task<LotReference> ResolveLot(Guid itemId, string code, DateTimeOffset? expiresAt, bool create, CancellationToken cancellationToken);

    Task<SerialReference> ResolveSerial(Guid itemId, string code, Guid? lotId, bool create, CancellationToken cancellationToken);

    Task<LotReference?> FindLot(Guid lotId, CancellationToken cancellationToken);

    Task<SerialReference?> FindSerial(Guid serialId, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, LotReference>> FindLots(IReadOnlyList<Guid> lotIds, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, SerialReference>> FindSerials(IReadOnlyList<Guid> serialIds, CancellationToken cancellationToken);
}

public sealed record DispositionLine(
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    decimal Quantity,
    string Uom,
    string TargetStatus,
    Guid? LotId = null,
    Guid? SerialId = null,
    string? Ownership = null,
    Guid? OwnerPartyId = null);

public sealed record DispositionRequest(
    string IdempotencyKey,
    Guid LegalEntityId,
    Guid? InspectionId,
    IReadOnlyList<DispositionLine> Lines,
    Guid? NonconformanceId = null);

public sealed record StockDispositionReference(
    Guid StockDispositionId,
    Guid PostingId,
    string Reference);

public interface IStockStatusApplier
{
    Task<StockDispositionReference> ApplyDisposition(DispositionRequest request, CancellationToken cancellationToken);
}

public sealed record QualitySourceEvent(
    Guid EventId,
    InspectionSourceType SourceType,
    Guid SourceDocumentId,
    string DocumentNumber,
    Guid ItemId,
    Guid? LotId,
    string? LotCode,
    decimal Quantity,
    string Uom,
    DateTimeOffset OccurredAt);

public interface IQualitySourceEventReader
{
    Task<IReadOnlyList<QualitySourceEvent>> List(
        Guid legalEntityId,
        Guid itemId,
        InspectionSourceType sourceType,
        CancellationToken cancellationToken);

    Task<QualitySourceEvent?> Find(
        Guid legalEntityId,
        Guid itemId,
        InspectionSourceType sourceType,
        Guid eventId,
        CancellationToken cancellationToken);
}

public sealed record LotContext(
    Guid LotId,
    Guid ItemId,
    Guid LegalEntityId,
    Guid WarehouseId,
    Guid StorageLocationId,
    string StockStatus,
    decimal OnHand,
    string Uom);

public interface ILotContextReader
{
    Task<LotContext?> GetLotContext(
        Guid lotId,
        Guid legalEntityId,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, LotContext>> GetMany(
        IReadOnlyList<Guid> lotIds,
        Guid legalEntityId,
        CancellationToken cancellationToken);
}

public enum GenealogyDirection
{
    Backward,
    Forward
}

public sealed record ItemUnitCost(
    Guid ItemId,
    decimal UnitCost,
    string Currency,
    string Source);

public interface IItemUnitCostReader
{
    Task<IReadOnlyDictionary<Guid, ItemUnitCost>> GetMany(
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken);
}

public sealed record InventorySettingsSnapshot(
    Guid LegalEntityId,
    int TransitTimeoutDays,
    int ReservationExpiryDays,
    string ValuationMethod,
    int Version);

public interface IInventorySettingsReader
{
    Task<InventorySettingsSnapshot> Get(Guid tenantId, Guid legalEntityId, CancellationToken cancellationToken);
}

public sealed record InventoryControlFacts(decimal Valuation, int PendingPostingCount);

public interface IInventoryControlFactsReader
{
    Task<InventoryControlFacts> Get(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset periodStartInclusive,
        DateTimeOffset periodEndExclusive,
        CancellationToken cancellationToken);
}
