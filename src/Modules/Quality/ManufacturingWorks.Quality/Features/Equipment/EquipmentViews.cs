namespace ManufacturingWorks.Quality;

internal sealed record MeasurementEquipmentView(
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

internal sealed record CalibrationRecordView(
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

internal sealed record CreateMeasurementEquipmentRequest(
    Guid LegalEntityId,
    string? Code,
    string? Name,
    string? SerialNumber,
    string? Location,
    int? CalibrationIntervalDays,
    string? Status = null);

internal sealed record UpdateMeasurementEquipmentRequest(
    string? Name,
    string? Location,
    int? CalibrationIntervalDays,
    string? Status);

internal sealed record RecordCalibrationRequest(
    DateTimeOffset? PerformedAt,
    string? Result,
    string? CertificateReference,
    string? Notes,
    DateTimeOffset? NextDueAt,
    bool? ReturnToService);
