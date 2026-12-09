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

public sealed record ReservationConsumptionRequest(
    string IdempotencyKey,
    Guid ReservationId,
    decimal Quantity);

public sealed record ReservationConsumption(
    Guid ReservationId,
    decimal ConsumedQuantity,
    decimal RemainingQuantity);

public interface IStockReservations
{
    Task<Reservation> Reserve(ReservationRequest request, CancellationToken cancellationToken);

    Task Release(Guid reservationId, CancellationToken cancellationToken);

    Task<ReservationConsumption> Consume(ReservationConsumptionRequest request, CancellationToken cancellationToken);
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
    IReadOnlyList<Guid>? ParentLotIds = null);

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

    Task<StockMovement> PostSalesReturnReceipt(StockMovementRequest request, CancellationToken cancellationToken);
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
    Guid InspectionId,
    IReadOnlyList<DispositionLine> Lines,
    Guid? NonconformanceId = null);

public interface IStockStatusApplier
{
    Task ApplyDisposition(DispositionRequest request, CancellationToken cancellationToken);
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
