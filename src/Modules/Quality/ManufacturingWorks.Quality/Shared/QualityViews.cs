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
    IReadOnlyList<CreateInspectionCharacteristic>? Characteristics);

internal sealed record CreateInspectionPlanRevisionRequest(
    string? SamplingRule,
    IReadOnlyList<CreateInspectionCharacteristic>? Characteristics);

internal sealed record InspectionResultView(
    Guid Id,
    string CharacteristicCode,
    string? MeasuredValue,
    string Uom,
    string? Observation,
    bool Passed,
    DateTimeOffset RecordedAt);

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

internal sealed record InspectionView(
    Guid Id,
    string InspectionNumber,
    Guid InspectionPlanId,
    Guid PlanRevisionId,
    string SourceType,
    string SourceEventId,
    Guid? SourceDocumentId,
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
    IReadOnlyList<InspectionResultView> Results,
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
    bool Passed);

internal sealed record DispositionView(
    Guid Id,
    Guid NonconformanceId,
    Guid? InspectionId,
    string Decision,
    QuantityView Quantity,
    string AppliesToStockStatus,
    Guid DecidedBy,
    DateTimeOffset DecidedAt,
    IReadOnlyList<DocumentRefView> MovementReferences);

internal sealed record NonconformanceView(
    Guid Id,
    string NonconformanceNumber,
    Guid ItemId,
    Guid LegalEntityId,
    Guid? InspectionId,
    Guid? LotId,
    QuantityView QuantityAffected,
    QuantityView RemainingQuantity,
    string ReasonCode,
    DateTimeOffset DetectedAt,
    string Status,
    DateTimeOffset? ClosedAt,
    string? CorrectionReasonCode,
    Guid? SuccessorNonconformanceId,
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

internal sealed record CorrectNonconformanceRequest(
    string? ReasonCode,
    Guid? SuccessorNonconformanceId);

internal sealed record CreateNonconformanceRequest(
    Guid ItemId,
    Guid LegalEntityId,
    Guid? InspectionId,
    Guid? LotId,
    QuantityPayload? QuantityAffected,
    string? ReasonCode,
    DateTimeOffset DetectedAt);

internal sealed record CreateDispositionRequest(
    string? Decision,
    QuantityPayload? Quantity,
    string? AppliesToStockStatus,
    Guid? InspectionId);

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
