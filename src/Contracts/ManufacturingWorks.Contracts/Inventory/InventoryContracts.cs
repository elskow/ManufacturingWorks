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

public sealed record StockAvailabilityQuery(
    Guid LegalEntityId,
    Guid ItemId,
    Guid? WarehouseId = null,
    Guid? StorageLocationId = null,
    Guid? LotId = null,
    Guid? SerialId = null);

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
    string Uom);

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
    Guid? SerialId = null);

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
    string Status);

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

public sealed record ReservationConsumptionRequest(
    string IdempotencyKey,
    Guid ReservationId,
    decimal Quantity);

public sealed record ReservationConsumption(
    Guid ReservationId,
    decimal ConsumedQuantity,
    decimal RemainingQuantity);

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

    Task<ReservationConsumption> Consume(ReservationConsumptionRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyList<ReservationConsumption>> ConsumeMany(
        IReadOnlyList<ReservationConsumptionRequest> requests,
        CancellationToken cancellationToken);
}

public sealed record StockMovementLine(
    Guid ItemId,
    decimal Quantity,
    string Uom,
    Guid WarehouseId,
    Guid StorageLocationId,
    decimal? UnitCost = null,
    Guid? LotId = null,
    Guid? SerialId = null,
    IReadOnlyList<Guid>? ParentLotIds = null,
    string? LotCode = null,
    DateTimeOffset? LotExpiresAt = null,
    string? SerialCode = null);

public sealed record StockMovementRequest(
    string IdempotencyKey,
    Guid LegalEntityId,
    DocumentReference Source,
    IReadOnlyList<StockMovementLine> Lines);

public sealed record StockMovement(
    Guid PostingId,
    string DocumentNumber,
    IReadOnlyList<Guid> LedgerEntryIds,
    decimal TotalValue,
    string Currency);

public interface IStockMovementPostings
{
    Task<StockMovement> PostGoodsReceipt(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostGoodsIssue(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostProductionOutput(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostProductionIssue(StockMovementRequest request, CancellationToken cancellationToken);

    Task<StockMovement> PostSalesReturnReceipt(StockMovementRequest request, CancellationToken cancellationToken);
}

public sealed record LotReference(Guid Id, Guid ItemId, string Code, DateTimeOffset? ExpiresAt);

public sealed record SerialReference(Guid Id, Guid ItemId, string Code, Guid? LotId);

public interface ITrackingDirectory
{
    Task<LotReference> ResolveLot(Guid itemId, string code, DateTimeOffset? expiresAt, bool create, CancellationToken cancellationToken);

    Task<SerialReference> ResolveSerial(Guid itemId, string code, Guid? lotId, bool create, CancellationToken cancellationToken);
}

public sealed record DispositionLine(
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    decimal Quantity,
    string Uom,
    string TargetStatus,
    Guid? LotId = null,
    Guid? SerialId = null);

public sealed record DispositionRequest(
    string IdempotencyKey,
    Guid LegalEntityId,
    Guid? InspectionId,
    IReadOnlyList<DispositionLine> Lines,
    Guid? NonconformanceId = null,
    string? SourceStatus = null);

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

public enum GenealogyDirection
{
    Backward,
    Forward,
}

public sealed record GenealogyLink(
    Guid InputLotId,
    Guid OutputLotId,
    Guid ProductionOrderId,
    decimal Quantity,
    string Uom);

public interface ILotGenealogyReader
{
    Task<IReadOnlyList<GenealogyLink>> Read(
        Guid lotId,
        GenealogyDirection direction,
        CancellationToken cancellationToken);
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
