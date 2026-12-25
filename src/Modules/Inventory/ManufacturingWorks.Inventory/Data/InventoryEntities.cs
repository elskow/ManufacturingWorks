namespace ManufacturingWorks.Inventory;

public sealed record StockLedgerEntry : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid PostingId { get; init; }
    public Guid ItemId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public string StockStatus { get; init; } = "";
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
    public decimal Quantity { get; init; }
    public decimal UnitCost { get; init; }
    public decimal Value { get; init; }
    public string Currency { get; init; } = "";
    public string SourceModule { get; init; } = "";
    public string SourceType { get; init; } = "";
    public Guid SourceId { get; init; }
    public string DocumentNumber { get; init; } = "";
    public Guid ActorUserId { get; init; }
    public Guid EventId { get; init; }
    public string CorrelationId { get; init; } = "";
    public DateTimeOffset PostedAt { get; init; }
    public Guid? ReversalOfEntryId { get; init; }
}

public sealed record StockBalance : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public string StockStatus { get; init; } = "";
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
    public decimal Quantity { get; init; }
    public decimal Reserved { get; init; }
    public decimal Value { get; init; }
    public decimal AverageCost { get; init; }
    public int Version { get; init; }
}

public sealed record PickTask : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Number { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Status { get; init; } = "";
    public Guid? StockPostingId { get; init; }
    public string? CancelReason { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}

public sealed record PickTaskLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PickTaskId { get; init; }
    public int LineNumber { get; init; }
    public Guid StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public decimal Quantity { get; init; }
    public decimal? PickedQuantity { get; init; }
}

public sealed record StandardCost
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public decimal UnitCost { get; init; }
    public int Version { get; init; }
    public Guid UpdatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record InventorySetting
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int TransitTimeoutDays { get; init; }
    public int ReservationExpiryDays { get; init; }
    public string ValuationMethod { get; init; } = InventoryValuationMethods.MovingAverage;
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record StockValuation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
    public decimal Quantity { get; init; }
    public decimal Value { get; init; }
    public decimal AverageCost { get; init; }
    public int Version { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record InventoryCostLayer : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid? StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public string StockStatus { get; init; } = "";
    public string Ownership { get; init; } = StockOwnership.Owned;
    public Guid? OwnerPartyId { get; init; }
    public Guid? SourceLedgerEntryId { get; init; }
    public int? SourceLineNumber { get; init; }
    public decimal OriginalQuantity { get; init; }
    public decimal RemainingQuantity { get; init; }
    public decimal UnitCost { get; init; }
    public decimal OriginalValue { get; init; }
    public decimal RemainingValue { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record InventoryCostLayerAllocation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LayerId { get; init; }
    public Guid? IssueLedgerEntryId { get; init; }
    public int? IssueLineNumber { get; init; }
    public decimal Quantity { get; init; }
    public decimal UnitCost { get; init; }
    public decimal Value { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record Reservation : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public string StockStatus { get; init; } = "";
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
    public decimal Quantity { get; init; }
    public decimal ReleasedQuantity { get; init; }
    public decimal ConsumedQuantity { get; init; }
    public string Uom { get; init; } = "";
    public string DemandModule { get; init; } = "";
    public string DemandType { get; init; } = "";
    public Guid DemandId { get; init; }
    public string IdempotencyKey { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? ReleasedAt { get; init; }
    public DateTimeOffset? ConsumedAt { get; init; }
    public string? ReleaseReason { get; init; }
    public string? ReleasedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record ReservationReleaseRecord
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ReservationId { get; init; }
    public decimal Quantity { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ReservationConsumptionRecord
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string IdempotencyKey { get; init; } = "";
    public Guid ReservationId { get; init; }
    public decimal Quantity { get; init; }
    public decimal RemainingOpenQuantity { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record Lot : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ItemId { get; init; }
    public string Code { get; init; } = "";
    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record SerialNumber : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ItemId { get; init; }
    public string Code { get; init; } = "";
    public Guid? LotId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record LotGenealogy
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid InputLotId { get; init; }
    public Guid OutputLotId { get; init; }
    public Guid? ProductionOrderId { get; init; }
    public string SourceModule { get; init; } = "";
    public string SourceType { get; init; } = "";
    public Guid SourceId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record StockTransfer : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Reference { get; init; } = "";
    public string Status { get; init; } = "";
    public Guid FromWarehouseId { get; init; }
    public Guid FromStorageLocationId { get; init; }
    public Guid ToWarehouseId { get; init; }
    public Guid ToStorageLocationId { get; init; }
    public DateTimeOffset IssuedAt { get; init; }
    public DateTimeOffset? ShippedAt { get; init; }
    public DateTimeOffset? ReceivedAt { get; init; }
    public DateTimeOffset PlannedArrivalAt { get; init; }
    public int Version { get; init; }
    public string IdempotencyKey { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public Guid ActorUserId { get; init; }
    public string CorrelationId { get; init; } = "";
}

public sealed record StockTransferLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid TransferId { get; init; }
    public Guid ItemId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public string FromOwnership { get; init; } = "owned";
    public Guid? FromOwnerPartyId { get; init; }
    public string ToOwnership { get; init; } = "owned";
    public Guid? ToOwnerPartyId { get; init; }
    public decimal UnitCost { get; init; }
    public decimal Value { get; init; }
    public Guid IssuePostingId { get; init; }
    public Guid? ReceiptPostingId { get; init; }
}

public sealed record StockAdjustment : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Number { get; init; } = "";
    public string Status { get; init; } = "";
    public string ReasonCode { get; init; } = "";
    public Guid? EvidenceAttachmentId { get; init; }
    public Guid? ApprovalInstanceId { get; init; }
    public bool ThresholdExceeded { get; init; }
    public decimal QuantityDelta { get; init; }
    public decimal ValueDelta { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public Guid ActorUserId { get; init; }
    public string IdempotencyKey { get; init; } = "";
    public string CorrelationId { get; init; } = "";
}

public sealed record StockAdjustmentLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid AdjustmentId { get; init; }
    public Guid ItemId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public string StockStatus { get; init; } = "";
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
    public decimal QuantityDelta { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitCost { get; init; }
    public decimal ValueDelta { get; init; }
    public Guid? ReversalOfEntryId { get; init; }
    public Guid PostingId { get; init; }
}

public sealed record CycleCount : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Number { get; init; } = "";
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public string Status { get; init; } = "";
    public Guid? ApprovalInstanceId { get; init; }
    public DateTimeOffset CountedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public int Version { get; init; }
    public Guid ActorUserId { get; init; }
    public string IdempotencyKey { get; init; } = "";
    public string CorrelationId { get; init; } = "";
}

public sealed record CycleCountLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid CycleCountId { get; init; }
    public Guid ItemId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public string StockStatus { get; init; } = "";
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
    public decimal ProjectedQuantity { get; init; }
    public decimal CountedQuantity { get; init; }
    public decimal DifferenceQuantity { get; init; }
    public string Uom { get; init; } = "";
    public Guid? AdjustmentId { get; init; }
}

public sealed record StockPosting : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Kind { get; init; } = "";
    public string DocumentNumber { get; init; } = "";
    public string SourceModule { get; init; } = "";
    public string SourceType { get; init; } = "";
    public Guid SourceId { get; init; }
    public int? SourceVersion { get; init; }
    public decimal TotalValue { get; init; }
    public string Currency { get; init; } = "";
    public DateTimeOffset PostedAt { get; init; }
    public Guid ActorUserId { get; init; }
    public string CorrelationId { get; init; } = "";
    public string IdempotencyKey { get; init; } = "";
    public string AccountingEventType { get; init; } = "";
    public string AccountingStatus { get; init; } = "not_applicable";
    public Guid? JournalEntryId { get; init; }
    public string? JournalEntryNumber { get; init; }
    public string? AccountingCode { get; init; }
    public decimal VarianceValue { get; init; }
    public string? VarianceAccountingEventType { get; init; }
    public string VarianceAccountingStatus { get; init; } = "not_applicable";
    public Guid? VarianceJournalEntryId { get; init; }
    public string? VarianceJournalEntryNumber { get; init; }
    public string? VarianceAccountingCode { get; init; }
}

public sealed record PostingKey
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Kind { get; init; } = "";
    public string IdempotencyKey { get; init; } = "";
    public string RequestFingerprint { get; init; } = "";
    public Guid PostingId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record OutboxMessage : IOutboxMessage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public string CorrelationId { get; set; } = "";
}

public sealed record StockDisposition : IIdentifiedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid? InspectionId { get; init; }
    public Guid? NonconformanceId { get; init; }
    public string Reference { get; init; } = "";
    public DateTimeOffset PostedAt { get; init; }
    public Guid ActorUserId { get; init; }
    public Guid EventId { get; init; }
    public string CorrelationId { get; init; } = "";
}

public sealed record StockDispositionLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid DispositionId { get; init; }
    public Guid ItemId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public string PriorStatus { get; init; } = "";
    public string NewStatus { get; init; } = "";
    public string Ownership { get; init; } = "owned";
    public Guid? OwnerPartyId { get; init; }
    public Guid PostingId { get; init; }
}
