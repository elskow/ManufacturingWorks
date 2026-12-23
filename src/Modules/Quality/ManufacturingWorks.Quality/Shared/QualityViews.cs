namespace ManufacturingWorks.Quality;

internal sealed record InspectionCharacteristicView(
    Guid Id,
    string Code,
    string Uom,
    string CharacteristicType,
    string? LowerLimit,
    string? UpperLimit,
    int Precision);

internal sealed record InspectionPlanRevisionView(
    Guid Id,
    Guid InspectionPlanId,
    int RevisionNumber,
    string SamplingRule,
    int? SampleSize,
    IReadOnlyList<InspectionCharacteristicView> Characteristics,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset CreatedAt);

internal sealed record InspectionPlanView(
    Guid Id,
    string PlanNumber,
    Guid ItemId,
    Guid LegalEntityId,
    string SourceType,
    string Status,
    Guid CurrentRevisionId,
    IReadOnlyList<InspectionPlanRevisionView> Revisions,
    bool CurrentRevisionPinned,
    int Version);

internal sealed record CreateInspectionCharacteristic(
    string? Code,
    string? Uom,
    string? LowerLimit,
    string? UpperLimit,
    int Precision,
    string? CharacteristicType = null);

internal sealed record CreateInspectionPlanRequest(
    Guid ItemId,
    Guid LegalEntityId,
    string? SourceType,
    string? SamplingRule,
    IReadOnlyList<CreateInspectionCharacteristic>? Characteristics,
    int? SampleSize = null);

internal sealed record CreateInspectionPlanRevisionRequest(
    string? SamplingRule,
    IReadOnlyList<CreateInspectionCharacteristic>? Characteristics,
    int? SampleSize = null);

internal sealed record InspectionResultView(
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

internal sealed record InspectionResultAmendmentView(
    Guid Id,
    Guid InspectionResultId,
    string CharacteristicCode,
    int SampleNumber,
    string Reason,
    string? PreviousMeasuredValue,
    string? PreviousObservation,
    bool PreviousPassed,
    string? NewMeasuredValue,
    string? NewObservation,
    bool NewPassed,
    Guid AmendedByUserId,
    DateTimeOffset AmendedAt);

internal sealed record InspectionSampleView(
    int SampleNumber,
    int ExpectedCount,
    bool Completed,
    bool Passed,
    IReadOnlyList<InspectionResultView> Results);

internal sealed record InspectionSourceEventView(
    Guid EventId,
    string SourceType,
    Guid SourceDocumentId,
    string DocumentNumber,
    Guid ItemId,
    Guid? LotId,
    string? LotCode,
    QuantityView Quantity,
    DateTimeOffset OccurredAt,
    Guid? ExistingInspectionId,
    string? ExistingInspectionNumber);

internal sealed record InspectionHistoryNonconformanceView(
    Guid Id,
    string NonconformanceNumber,
    string Status,
    string ReasonCode,
    string Severity,
    string SourceType,
    QuantityView QuantityAffected,
    QuantityView RemainingQuantity,
    Guid? LotId,
    DateTimeOffset DetectedAt,
    string? CorrectionReasonCode,
    Guid? SuccessorNonconformanceId,
    string? VoidReason,
    bool IsVoided);

internal sealed record InspectionHistoryView(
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
    IReadOnlyList<InspectionSampleView> Samples,
    string Status,
    Guid? InspectorId,
    DateTimeOffset OpenedAt,
    DateTimeOffset? CompletedAt,
    QuantityView? Quantity,
    QuantityView ReleasedQuantity,
    IReadOnlyList<InspectionResultView> Results,
    IReadOnlyList<InspectionHistoryNonconformanceView> Nonconformances,
    IReadOnlyList<DispositionView> Dispositions,
    IReadOnlyList<CorrectiveActionView> CorrectiveActions,
    IReadOnlyList<InspectionResultAmendmentView> Amendments,
    int Version);

internal sealed record InspectionView(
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
    QuantityView? Quantity,
    QuantityView ReleasedQuantity,
    string Status,
    Guid? InspectorId,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? ReleasedAt,
    Guid? ReleaseDispositionId,
    DateTimeOffset? ReleaseReversedAt,
    IReadOnlyList<DocumentRefView> ReleaseMovements,
    int SampleCount,
    IReadOnlyList<InspectionSampleView> Samples,
    IReadOnlyList<InspectionResultView> Results,
    IReadOnlyList<InspectionResultAmendmentView> Amendments,
    int Version);

internal sealed record CreateInspectionRequest(
    Guid ItemId,
    Guid LegalEntityId,
    string? SourceType,
    string? SourceEventId,
    Guid? SourceDocumentId,
    Guid? LotId,
    QuantityPayload? Quantity,
    Guid? InspectionPlanId);

internal sealed record CreateInspectionResultRequest(
    string? CharacteristicCode,
    string? MeasuredValue,
    string? Uom,
    string? Observation,
    bool Passed,
    Guid? EquipmentId = null,
    int? SampleNumber = 1);

internal sealed record AmendInspectionResultRequest(
    string? Reason,
    string? MeasuredValue,
    string? Observation,
    DateTimeOffset? InspectedAt = null);

internal sealed record DispositionView(
    Guid Id,
    Guid NonconformanceId,
    Guid? InspectionId,
    string Decision,
    QuantityView Quantity,
    string AppliesToStockStatus,
    Guid DecidedBy,
    DateTimeOffset DecidedAt,
    IReadOnlyList<DocumentRefView> MovementReferences,
    Guid? ReworkProductionOrderId,
    string? ReworkProductionOrderNumber);

internal sealed record NonconformanceView(
    Guid Id,
    string NonconformanceNumber,
    Guid ItemId,
    Guid LegalEntityId,
    Guid? InspectionId,
    Guid? LotId,
    Guid? CharacteristicId,
    int SampleNumber,
    QuantityView QuantityAffected,
    QuantityView RemainingQuantity,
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
    IReadOnlyList<DispositionView> Dispositions,
    int Version);

internal sealed record QualityReasonCodeView(
    Guid Id,
    string Code,
    string Description,
    bool IsActive,
    int Version);

internal sealed record CreateQualityReasonCodeRequest(
    string? Code,
    string? Description);

internal sealed record UpdateQualityReasonCodeRequest(
    string? Description,
    bool? IsActive);

internal sealed record CorrectNonconformanceRequest(
    string? ReasonCode,
    Guid? SuccessorNonconformanceId);

internal sealed record VoidNonconformanceRequest(string? Reason);

internal sealed record CreateNonconformanceRequest(
    Guid ItemId,
    Guid LegalEntityId,
    Guid? InspectionId,
    Guid? LotId,
    QuantityPayload? QuantityAffected,
    string? ReasonCode,
    DateTimeOffset? DetectedAt,
    string? Severity = null,
    string? SourceType = null,
    Guid? OwnerId = null,
    DateOnly? DueDate = null,
    string? Containment = null,
    Guid? CharacteristicId = null,
    Guid? SupplierId = null,
    Guid? PurchaseOrderId = null);

internal sealed record UpdateNonconformanceRequest(
    string? Severity,
    Guid? OwnerId,
    DateOnly? DueDate,
    string? Containment,
    Guid? SupplierId = null,
    Guid? PurchaseOrderId = null);

internal sealed record CreateDispositionRequest(
    string? Decision,
    QuantityPayload? Quantity,
    string? AppliesToStockStatus,
    Guid? InspectionId,
    ReworkProductionOrderPayload? ReworkProductionOrder = null);

internal sealed record ReworkProductionOrderPayload(
    DateOnly? PlannedStart,
    DateOnly? PlannedFinish,
    Guid? FacilityId,
    Guid? OutputItemId = null,
    QuantityPayload? Quantity = null);

internal sealed record CorrectiveActionView(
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

internal sealed record CreateCorrectiveActionRequest(
    Guid LegalEntityId,
    Guid OwnerId,
    DateOnly DueDate,
    string? RootCause,
    string? ActionTaken,
    IReadOnlyList<Guid>? NonconformanceIds);

internal sealed record CreateCorrectiveActionClosureRequest(string? VerificationNote);

internal sealed record UpdateCorrectiveActionRequest(
    Guid? OwnerId,
    DateOnly? DueDate,
    string? RootCause,
    string? ActionTaken,
    string? VerificationNote);

internal sealed record CorrectiveActionNonconformanceRequest(
    Guid? NonconformanceId = null,
    IReadOnlyList<Guid>? NonconformanceIds = null);
