using ManufacturingWorks.SharedKernel;
namespace ManufacturingWorks.Quality;

public sealed record InspectionPlan
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public string PlanNumber { get; init; } = "";
    public string SourceType { get; init; } = "";
    public string Status { get; init; } = "";
    public Guid CurrentRevisionId { get; init; }
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record InspectionPlanRevision
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid InspectionPlanId { get; init; }
    public int RevisionNumber { get; init; }
    public string SamplingRule { get; init; } = "";
    public int? SampleSize { get; init; }
    public int Version { get; init; }
    public DateTimeOffset ActivatedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record InspectionCharacteristic
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid RevisionId { get; init; }
    public int LineNumber { get; init; }
    public string Code { get; init; } = "";
    public string Uom { get; init; } = "";
    public string CharacteristicType { get; init; } = "numeric";
    public decimal? LowerLimit { get; init; }
    public decimal? UpperLimit { get; init; }
    public int Precision { get; init; }
}

public sealed record Inspection
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public string InspectionNumber { get; init; } = "";
    public Guid InspectionPlanId { get; init; }
    public Guid PlanRevisionId { get; init; }
    public string SourceType { get; init; } = "";
    public string SourceEventId { get; init; } = "";
    public Guid? SourceDocumentId { get; init; }
    public Guid? ReinspectionOfInspectionId { get; init; }
    public Guid? LotId { get; init; }
    public decimal? Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal ReleasedQuantity { get; init; }
    public int SampleCount { get; init; } = 1;
    public string Status { get; init; } = "";
    public Guid? InspectorId { get; init; }
    public DateTimeOffset OpenedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public int Version { get; init; }
    public Guid ActorUserId { get; init; }
    public string CorrelationId { get; init; } = "";
}

public sealed record InspectionResult
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid InspectionId { get; init; }
    public Guid CharacteristicId { get; init; }
    public int SampleNumber { get; init; } = 1;
    public string CharacteristicCode { get; init; } = "";
    public decimal? MeasuredValue { get; init; }
    public string Uom { get; init; } = "";
    public string? Observation { get; init; }
    public bool Passed { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
    public Guid RecordedByUserId { get; init; }
    public Guid? EquipmentId { get; init; }
}

public sealed record InspectionResultAmendment
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid InspectionId { get; init; }
    public Guid InspectionResultId { get; init; }
    public string Reason { get; init; } = "";
    public decimal? PreviousMeasuredValue { get; init; }
    public string? PreviousObservation { get; init; }
    public bool PreviousPassed { get; init; }
    public decimal? NewMeasuredValue { get; init; }
    public string? NewObservation { get; init; }
    public bool NewPassed { get; init; }
    public Guid AmendedByUserId { get; init; }
    public DateTimeOffset AmendedAt { get; init; }
}

public sealed record Nonconformance
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid ItemId { get; init; }
    public Guid? InspectionId { get; init; }
    public Guid? LotId { get; init; }
    public Guid? CharacteristicId { get; init; }
    public int SampleNumber { get; init; } = 1;
    public string NonconformanceNumber { get; init; } = "";
    public decimal QuantityAffected { get; init; }
    public decimal RemainingQuantity { get; init; }
    public string Uom { get; init; } = "";
    public string ReasonCode { get; init; } = "";
    public string Severity { get; init; } = "major";
    public string SourceType { get; init; } = "other";
    public Guid? SupplierId { get; init; }
    public Guid? PurchaseOrderId { get; init; }
    public string? PurchaseOrderNumber { get; init; }
    public string? SupplierCode { get; init; }
    public string? SupplierName { get; init; }
    public Guid? OwnerId { get; init; }
    public DateOnly? DueDate { get; init; }
    public string? Containment { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset DetectedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public string? CorrectionReasonCode { get; init; }
    public Guid? SuccessorNonconformanceId { get; init; }
    public string? VoidReason { get; init; }
    public DateTimeOffset? VoidedAt { get; init; }
    public int Version { get; init; }
    public Guid ActorUserId { get; init; }
    public string CorrelationId { get; init; } = "";
}

public sealed record MeasurementEquipment
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? SerialNumber { get; init; }
    public string? Location { get; init; }
    public string Status { get; init; } = "active";
    public int CalibrationIntervalDays { get; init; }
    public DateTimeOffset? LastCalibratedAt { get; init; }
    public DateTimeOffset? NextCalibrationDueAt { get; init; }
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record CalibrationRecord
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid EquipmentId { get; init; }
    public DateTimeOffset PerformedAt { get; init; }
    public Guid PerformedBy { get; init; }
    public string Result { get; init; } = "";
    public string? CertificateReference { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset? NextDueAt { get; init; }
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record QualityReasonCode
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Code { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsActive { get; init; }
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record CertificateOfAnalysis
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string? Number { get; init; }
    public Guid InspectionId { get; init; }
    public Guid LotId { get; init; }
    public Guid ItemId { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset? IssuedAt { get; init; }
    public Guid? IssuedByUserId { get; init; }
    public DateTimeOffset? VoidedAt { get; init; }
    public string? VoidReason { get; init; }
    public string SnapshotJson { get; init; } = "";
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record Disposition
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid NonconformanceId { get; init; }
    public Guid? InspectionId { get; init; }
    public string Decision { get; init; } = "";
    public string TargetStatus { get; init; } = "";
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public Guid DecidedByUserId { get; init; }
    public DateTimeOffset DecidedAt { get; init; }
    public string IdempotencyKey { get; init; } = "";
    public string RequestFingerprint { get; init; } = "";
    public string CorrelationId { get; init; } = "";
    public DateTimeOffset? ReversedAt { get; init; }
    public Guid? ReversalOfDispositionId { get; init; }
    public Guid? InventoryDispositionId { get; init; }
    public Guid? InventoryPostingId { get; init; }
    public Guid? ReworkProductionOrderId { get; init; }
    public string? ReworkProductionOrderNumber { get; init; }
}

public sealed record CorrectiveAction
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string ActionNumber { get; init; } = "";
    public Guid OwnerId { get; init; }
    public DateOnly DueDate { get; init; }
    public string Status { get; init; } = "";
    public string? RootCause { get; init; }
    public string? ActionTaken { get; init; }
    public string? VerificationNote { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public int Version { get; init; }
    public Guid ActorUserId { get; init; }
    public string CorrelationId { get; init; } = "";
}

public sealed record CorrectiveActionNonconformance
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid CorrectiveActionId { get; init; }
    public Guid NonconformanceId { get; init; }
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
