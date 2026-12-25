namespace ManufacturingWorks.Manufacturing;

public sealed record ProductionDefinition : IManufacturingDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public Guid ItemId { get; init; }
    public Guid? LegalEntityId { get; init; }
    public Guid? FacilityId { get; init; }
    public string ProductionModel { get; init; } = "";
    public string Status { get; init; } = "";
    public Guid? ActiveRevisionId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record ProductionDefinitionRevision
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid DefinitionId { get; init; }
    public string RevisionCode { get; init; } = "";
    public string Status { get; init; } = "";
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
    public int Version { get; init; }
    public DateTimeOffset? ActivatedAt { get; init; }
    public DateTimeOffset? LockedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record BomLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid RevisionId { get; init; }
    public int LineNumber { get; init; }
    public string LineType { get; init; } = "";
    public Guid ItemId { get; init; }
    public decimal QuantityPerParent { get; init; }
    public string Uom { get; init; } = "";
    public decimal ScrapFactor { get; init; }
    public string IssuePolicy { get; init; } = "";
    public decimal? PlannedYieldPercentage { get; init; }
    public string? OutputType { get; init; }
    public decimal? AllocationPercentage { get; init; }
}

public sealed record RoutingOperation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid RevisionId { get; init; }
    public int Sequence { get; init; }
    public Guid WorkCenterId { get; init; }
    public int SetupMinutes { get; init; }
    public decimal RunTimeMinutesPerUnit { get; init; }
    public string? Instructions { get; init; }
}

public sealed record WorkCenter : IManufacturingDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid FacilityId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record WorkCenterCalendarDay
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid WorkCenterId { get; init; }
    public int DayOfWeek { get; init; }
    public decimal CapacityMinutes { get; init; }
    public int Version { get; init; }
}

public sealed record WorkCenterCalendarException
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid WorkCenterId { get; init; }
    public DateOnly Date { get; init; }
    public decimal CapacityMinutes { get; init; }
    public string? Note { get; init; }
    public int Version { get; init; }
}

public sealed record WorkCenterRate
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid WorkCenterId { get; init; }
    public decimal LaborRatePerHour { get; init; }
    public decimal MachineRatePerHour { get; init; }
    public decimal OverheadPercentage { get; init; }
    public string Currency { get; init; } = "";
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ProductionOrder : IManufacturingDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string OrderNumber { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public Guid FacilityId { get; init; }
    public Guid? DepartmentId { get; init; }
    public Guid OutputItemId { get; init; }
    public decimal PlannedQuantity { get; init; }
    public string Uom { get; init; } = "";
    public string ProductionModel { get; init; } = "";
    public Guid DefinitionId { get; init; }
    public Guid DefinitionRevisionId { get; init; }
    public Guid? RoutingRevisionId { get; init; }
    public string RevisionCode { get; init; } = "";
    public string? DefinitionSnapshot { get; init; }
    public string Status { get; init; } = "";
    public DateOnly PlannedStart { get; init; }
    public DateOnly PlannedFinish { get; init; }
    public decimal OutputQuantity { get; init; }
    public decimal ScrapQuantity { get; init; }
    public decimal LossQuantity { get; init; }
    public decimal? Yield { get; init; }
    public Guid? ParentProductionOrderId { get; init; }
    public Guid? ParentLotId { get; init; }
    public Guid? OutputLotId { get; init; }
    public string? CancellationReason { get; init; }
    public string? HoldReason { get; init; }
    public int[]? ReworkOperationSequences { get; init; }
    public Guid? MaterialPlanId { get; init; }
    public Guid? SourceNonconformanceId { get; init; }
    public string? SourceNonconformanceNumber { get; init; }

    public decimal MaterialValue { get; init; }
    public decimal LaborValue { get; init; }
    public decimal MachineValue { get; init; }
    public decimal OverheadValue { get; init; }
    public decimal WipValue { get; init; }
    public decimal? VarianceValue { get; init; }
    public string Currency { get; init; } = "";
    public string? PostingReference { get; init; }
    public DateTimeOffset? ReleasedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record ProductionOrderMaterial
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public int LineNumber { get; init; }
    public Guid? BomLineId { get; init; }
    public Guid ItemId { get; init; }
    public decimal RequiredQuantity { get; init; }
    public decimal IssuedQuantity { get; init; }
    public decimal ConsumedQuantity { get; init; }
    public decimal OverConsumedQuantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal ScrapFactor { get; init; }
    public string IssuePolicy { get; init; } = "";
    public Guid? ReservationId { get; init; }
    public DateOnly? RequiredDate { get; init; }
}

public sealed record ProductionOrderOperation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public int Sequence { get; init; }
    public Guid WorkCenterId { get; init; }
    public int SetupMinutes { get; init; }
    public decimal RunTimeMinutesPerUnit { get; init; }
    public decimal PlannedQuantity { get; init; }
    public decimal StartedQuantity { get; init; }
    public decimal CompletedQuantity { get; init; }
    public decimal RejectedQuantity { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public Guid? OperatorUserId { get; init; }
}

public sealed record ProductionReport : IManufacturingDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public string ReportType { get; init; } = "";
    public string? ReportNumber { get; init; }
    public int? OperationSequence { get; init; }
    public Guid? WorkCenterId { get; init; }
    public decimal? StartedQuantity { get; init; }
    public decimal? CompletedQuantity { get; init; }
    public decimal? RejectedQuantity { get; init; }
    public decimal? LaborMinutes { get; init; }
    public decimal? MachineMinutes { get; init; }
    public decimal? LaborRatePerHour { get; init; }
    public decimal? MachineRatePerHour { get; init; }
    public decimal? OverheadPercentage { get; init; }
    public decimal? MovementValue { get; init; }
    public decimal? ConsumptionValue { get; init; }
    public string? Currency { get; init; }
    public Guid ReportedBy { get; init; }
    public DateTimeOffset ReportedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ProductionReportConsumption
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ReportId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public Guid MaterialLineId { get; init; }
    public int? OperationSequence { get; init; }
    public Guid ItemId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public Guid? WarehouseId { get; init; }
    public Guid? StorageLocationId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal MovementQuantity { get; init; }
    public decimal? UnitCost { get; init; }
    public decimal PlannedQuantity { get; init; }
    public decimal OverConsumptionQuantity { get; init; }
    public string? OverrideReason { get; init; }
    public string MovementReference { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ProductionReportOutput
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ReportId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public int LineNumber { get; init; }
    public Guid ItemId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public Guid? WarehouseId { get; init; }
    public Guid? StorageLocationId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal? UnitCost { get; init; }
    public decimal PlannedOutputPercentage { get; init; }
    public decimal YieldPercentage { get; init; }
    public string QualityStatus { get; init; } = "";
    public string MovementReference { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ProductionReportReversal
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid OriginalReportId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public string Reason { get; init; } = "";
    public string ReversalMovementReference { get; init; } = "";
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record MaterialReturn : IManufacturingDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public string ReturnNumber { get; init; } = "";
    public string Reason { get; init; } = "";
    public string MovementReference { get; init; } = "";
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record MaterialReturnLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid MaterialReturnId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public Guid MaterialLineId { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal BaseQuantity { get; init; }
    public string BaseUom { get; init; } = "";
    public Guid? LotId { get; init; }
    public Guid? SerialId { get; init; }
    public Guid WarehouseId { get; init; }
    public Guid StorageLocationId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ScrapRecord
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ReportId { get; init; }
    public Guid ProductionOrderId { get; init; }
    public int OperationSequence { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public string Kind { get; init; } = "";
    public string ReasonCode { get; init; } = "";
    public string? Note { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record MaterialPlan : IManufacturingDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string RunKey { get; init; } = "";
    public DateOnly HorizonStart { get; init; }
    public DateOnly HorizonEnd { get; init; }
    public string Status { get; init; } = "";
    public int PlannedOrderCount { get; init; }
    public int PurchaseSuggestionCount { get; init; }
    public string PurchaseSuggestionStatus { get; init; } = "completed";
    public string? PurchaseSuggestionFailureCode { get; init; }
    public string? PurchaseSuggestionFailureMessage { get; init; }
    public string[] WarningCodes { get; init; } = [];
    public Guid CreatedBy { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}

public sealed record MaterialPlanLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PlanId { get; init; }
    public Guid ItemId { get; init; }
    public DateOnly BucketStart { get; init; }
    public DateOnly BucketEnd { get; init; }
    public decimal DemandQuantity { get; init; }
    public decimal SupplyQuantity { get; init; }
    public decimal NetRequirement { get; init; }
    public string Uom { get; init; } = "";
    public string Action { get; init; } = "";
    public Guid? ProductionOrderId { get; init; }
    public Guid? PlannedOrderId { get; init; }
    public string? SourceReference { get; init; }
    public string[] DemandPegs { get; init; } = [];
    public string[] SupplyPegs { get; init; } = [];
    public DateOnly NeedDate { get; init; }
}

public sealed record PlannedOrder : IManufacturingDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid MaterialPlanId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public DateOnly NeedDate { get; init; }
    public string? PeggedDemandDocument { get; init; }
    public string Action { get; init; } = "";
    public string Status { get; init; } = "";
    public string ProductionModel { get; init; } = "";
    public Guid? ProductionOrderId { get; init; }
    public Guid? DefinitionId { get; init; }
    public Guid? DefinitionRevisionId { get; init; }
    public Guid? FacilityId { get; init; }
    public DateOnly? PlannedStart { get; init; }
    public DateOnly? PlannedFinish { get; init; }
    public int Version { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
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

public sealed record IdempotencyKey
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Operation { get; init; } = "";
    public string Key { get; init; } = "";
    public Guid ResourceId { get; init; }
    public string RequestFingerprint { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}
