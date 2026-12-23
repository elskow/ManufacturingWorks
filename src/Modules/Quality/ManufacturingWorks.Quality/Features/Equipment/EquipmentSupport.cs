using ManufacturingWorks.Contracts;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Quality;

internal static class EquipmentStatuses
{
    internal const string Active = "active";
    internal const string InCalibration = "in_calibration";
    internal const string OutOfService = "out_of_service";
    internal const string Retired = "retired";

    internal static readonly string[] All =
    [
        Active,
        InCalibration,
        OutOfService,
        Retired,
    ];

    internal static string Ensure(string? value, string field)
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();

        if (!All.Contains(normalized, StringComparer.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "status must be active, in_calibration, out_of_service, or retired.",
                new Dictionary<string, string> { [field] = "active, in_calibration, out_of_service, or retired." });
        }

        return normalized;
    }

    internal static bool IsUsable(string status) => status is Active or InCalibration;
}

internal static class CalibrationResults
{
    internal const string Passed = "passed";
    internal const string Failed = "failed";
    internal const string Adjusted = "adjusted";

    internal static readonly string[] All =
    [
        Passed,
        Failed,
        Adjusted,
    ];

    internal static string Ensure(string? value)
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();

        if (!All.Contains(normalized, StringComparer.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "result must be passed, failed, or adjusted.",
                new Dictionary<string, string> { ["result"] = "passed, failed, or adjusted." });
        }

        return normalized;
    }
}

internal static class EquipmentRules
{
    internal const int MaxIntervalDays = 36500;

    internal static string NormalizeCode(string? value) =>
        Format.Text(value, "code", 64, true).ToUpperInvariant();

    internal static int EnsureInterval(int? value, string field)
    {
        if (value is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "calibrationIntervalDays is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }

        if (value is < 1 or > MaxIntervalDays)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"calibrationIntervalDays must be between 1 and {MaxIntervalDays}.",
                new Dictionary<string, string> { [field] = $"1 to {MaxIntervalDays} days." });
        }

        return value.Value;
    }

    internal static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    internal static void EnsureCalibrationCovers(
        MeasurementEquipment equipment,
        Guid legalEntityId,
        DateTimeOffset observedAt)
    {
        if (equipment.LegalEntityId != legalEntityId)
        {
            throw CalibrationExpired(equipment, "The measuring equipment belongs to another legal entity.");
        }

        if (!EquipmentStatuses.IsUsable(equipment.Status))
        {
            throw CalibrationExpired(equipment, $"The measuring equipment is {equipment.Status}.");
        }

        if (equipment.LastCalibratedAt is null)
        {
            throw CalibrationExpired(equipment, "The measuring equipment has no completed calibration.");
        }

        if (equipment.NextCalibrationDueAt is { } due && due < observedAt)
        {
            throw CalibrationExpired(equipment, "The measuring equipment calibration is overdue.");
        }
    }

    private static Rejection CalibrationExpired(MeasurementEquipment equipment, string message) =>
        new(
            RejectionCodes.QUALITY_EQUIPMENT_CALIBRATION_EXPIRED,
            message,
            new Dictionary<string, string>
            {
                ["equipmentId"] = equipment.Id.ToString(),
                ["status"] = equipment.Status,
            });
}

internal static class EquipmentViews
{
    internal static bool IsOverdue(MeasurementEquipment equipment, DateTimeOffset now) =>
        equipment.Status != EquipmentStatuses.Retired
        && equipment.NextCalibrationDueAt is { } due
        && due < now;

    internal static MeasurementEquipmentView View(MeasurementEquipment equipment, DateTimeOffset now) => new(
        equipment.Id,
        equipment.LegalEntityId,
        equipment.Code,
        equipment.Name,
        equipment.SerialNumber,
        equipment.Location,
        equipment.Status,
        equipment.CalibrationIntervalDays,
        equipment.LastCalibratedAt,
        equipment.NextCalibrationDueAt,
        IsOverdue(equipment, now),
        equipment.Version);

    internal static CalibrationRecordView RecordView(CalibrationRecord record) => new(
        record.Id,
        record.EquipmentId,
        record.PerformedAt,
        record.PerformedBy,
        record.Result,
        record.CertificateReference,
        record.Notes,
        record.NextDueAt,
        record.Version,
        record.CreatedAt);
}
