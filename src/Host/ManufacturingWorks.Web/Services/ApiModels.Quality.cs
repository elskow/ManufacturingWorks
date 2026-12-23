using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;
public sealed record InspectionCharacteristic(
    Guid Id,
    string Code,
    string Uom,
    string CharacteristicType,
    string? LowerLimit,
    string? UpperLimit,
    int Precision);

public sealed record InspectionPlanRevision(
    Guid Id,
    Guid InspectionPlanId,
    int RevisionNumber,
    string SamplingRule,
    int? SampleSize,
    IReadOnlyList<InspectionCharacteristic> Characteristics,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset CreatedAt);

public sealed record InspectionPlan(
    Guid Id,
    string PlanNumber,
    Guid ItemId,
    Guid LegalEntityId,
    string SourceType,
    string Status,
    Guid CurrentRevisionId,
    IReadOnlyList<InspectionPlanRevision> Revisions,
    bool CurrentRevisionPinned,
    int Version);

public sealed record InspectionResult(
    Guid Id,
    string CharacteristicCode,
    string? MeasuredValue,
    string Uom,
    string? Observation,
    bool Passed,
    DateTimeOffset RecordedAt,
    Guid? EquipmentId,
    string? EquipmentCode,
    int SampleNumber);

public sealed record InspectionResultAmendment(
    Guid Id,
    Guid InspectionId,
    Guid InspectionResultId,
    string Reason,
    string? PreviousMeasuredValue,
    string? PreviousObservation,
    bool PreviousPassed,
    string? NewMeasuredValue,
    string? NewObservation,
    bool NewPassed,
    Guid AmendedByUserId,
    DateTimeOffset AmendedAt);

public sealed record InspectionSample(
    int SampleNumber,
    int ExpectedCount,
    bool Completed,
    bool Passed,
    IReadOnlyList<InspectionResult> Results);

public sealed record MeasurementEquipment(
    Guid Id,
    Guid LegalEntityId,
    string Code,
    string Name,
    string? SerialNumber,
    string? Location,
    string Status,
    int CalibrationIntervalDays,
    DateTimeOffset? LastCalibratedAt,
    DateTimeOffset? NextCalibrationDueAt,
    bool IsOverdue,
    int Version);

public sealed record CertificateSnapshotResult(
    string CharacteristicCode,
    string CharacteristicType,
    string Uom,
    string? LowerLimit,
    string? UpperLimit,
    string? MeasuredValue,
    string? Observation,
    bool Passed,
    string? EquipmentCode,
    int SampleNumber = 1);

public sealed record CertificateSnapshot(
    string LegalEntityName,
    string ItemCode,
    string ItemName,
    string? LotCode,
    string InspectionNumber,
    IReadOnlyList<CertificateSnapshotResult> Results,
    IReadOnlyList<string> EquipmentCodes);

public sealed record CertificateOfAnalysis(
    Guid Id,
    Guid LegalEntityId,
    string? Number,
    Guid InspectionId,
    Guid LotId,
    Guid ItemId,
    string Status,
    DateTimeOffset? IssuedAt,
    Guid? IssuedByUserId,
    DateTimeOffset? VoidedAt,
    string? VoidReason,
    CertificateSnapshot Snapshot,
    DateTimeOffset CreatedAt,
    int Version);

public sealed record CalibrationRecord(
    Guid Id,
    Guid EquipmentId,
    DateTimeOffset PerformedAt,
    Guid PerformedBy,
    string Result,
    string? CertificateReference,
    string? Notes,
    DateTimeOffset? NextDueAt,
    int Version,
    DateTimeOffset CreatedAt);

public sealed record Inspection(
    Guid Id,
    string InspectionNumber,
    Guid InspectionPlanId,
    Guid PlanRevisionId,
    string SourceType,
    string SourceEventId,
    Guid? SourceDocumentId,
    Guid? ReinspectionOfInspectionId,
    Guid LegalEntityId,
    Guid ItemId,
    Guid? LotId,
    QuantityValue? Quantity,
    QuantityValue ReleasedQuantity,
    string Status,
    Guid? InspectorId,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? ReleasedAt,
    Guid? ReleaseDispositionId,
    DateTimeOffset? ReleaseReversedAt,
    IReadOnlyList<DocumentRef> ReleaseMovements,
    int SampleCount,
    IReadOnlyList<InspectionSample> Samples,
    IReadOnlyList<InspectionResult> Results,
    IReadOnlyList<InspectionResultAmendment> Amendments,
    int Version);

public sealed record InspectionSourceEvent(
    Guid EventId,
    string SourceType,
    Guid SourceDocumentId,
    string DocumentNumber,
    Guid ItemId,
    Guid? LotId,
    string? LotCode,
    QuantityValue Quantity,
    DateTimeOffset OccurredAt,
    Guid? ExistingInspectionId,
    string? ExistingInspectionNumber);

public sealed record InspectionHistoryNonconformance(
    Guid Id,
    string NonconformanceNumber,
    string Status,
    string ReasonCode,
    string Severity,
    string SourceType,
    QuantityValue QuantityAffected,
    QuantityValue RemainingQuantity,
    Guid? LotId,
    DateTimeOffset DetectedAt,
    string? CorrectionReasonCode,
    Guid? SuccessorNonconformanceId,
    string? VoidReason,
    bool IsVoided);

public sealed record InspectionHistory(
    Guid InspectionId,
    string InspectionNumber,
    Guid LegalEntityId,
    Guid ItemId,
    Guid? LotId,
    string SourceType,
    string SourceEventId,
    Guid? SourceDocumentId,
    Guid? ReinspectionOfInspectionId,
    Guid InspectionPlanId,
    Guid PlanRevisionId,
    int PlanRevisionNumber,
    string SamplingRule,
    int SampleCount,
    IReadOnlyList<InspectionSample> Samples,
    string Status,
    Guid? InspectorId,
    DateTimeOffset OpenedAt,
    DateTimeOffset? CompletedAt,
    QuantityValue? Quantity,
    QuantityValue ReleasedQuantity,
    IReadOnlyList<InspectionResult> Results,
    IReadOnlyList<InspectionHistoryNonconformance> Nonconformances,
    IReadOnlyList<Disposition> Dispositions,
    IReadOnlyList<CorrectiveAction> CorrectiveActions,
    IReadOnlyList<InspectionResultAmendment> Amendments,
    int Version);

public sealed record Nonconformance(
    Guid Id,
    string NonconformanceNumber,
    Guid ItemId,
    Guid LegalEntityId,
    Guid? InspectionId,
    Guid? LotId,
    Guid? CharacteristicId,
    int SampleNumber,
    QuantityValue QuantityAffected,
    QuantityValue RemainingQuantity,
    string ReasonCode,
    string Severity,
    string SourceType,
    Guid? SupplierId,
    string? SupplierCode,
    string? SupplierName,
    Guid? PurchaseOrderId,
    string? PurchaseOrderNumber,
    Guid? OwnerId,
    DateOnly? DueDate,
    string? Containment,
    DateTimeOffset DetectedAt,
    string Status,
    DateTimeOffset? ClosedAt,
    string? CorrectionReasonCode,
    Guid? SuccessorNonconformanceId,
    string? VoidReason,
    DateTimeOffset? VoidedAt,
    bool IsVoided,
    IReadOnlyList<Disposition> Dispositions,
    int Version);

public sealed record QualityReasonCode(
    Guid Id,
    string Code,
    string Description,
    bool IsActive,
    int Version);

public sealed record CorrectiveAction(
    Guid Id,
    string ActionNumber,
    Guid LegalEntityId,
    Guid OwnerId,
    DateOnly DueDate,
    string Status,
    string? RootCause,
    string? ActionTaken,
    string? VerificationNote,
    IReadOnlyList<Guid> NonconformanceIds,
    DateTimeOffset? ClosedAt,
    int Version);

