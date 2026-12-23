using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionEndpoints
{

    private static async Task<(Nonconformance? Nonconformance, bool Created)> OpenFailureNonconformanceAsync(
        QualityDbContext database,
        IPurchaseOrderReferenceReader purchaseOrders,
        IBusinessPartnerDirectory businessPartners,
        IDocumentNumbering numbering,
        Inspection inspection,
        InspectionCharacteristic characteristic,
        int sampleNumber,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existing = await database.Nonconformances
            .AsNoTracking()
            .Where(
                x => x.TenantId == tenantId
                    && x.InspectionId == inspection.Id
                    && x.CharacteristicId == characteristic.Id
                    && x.SampleNumber == sampleNumber)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is not null)
        {
            return (existing, false);
        }

        var attribution = await NonconformanceSupplierAttributionRules.ResolveCreateAsync(
            tenantId,
            inspection.LegalEntityId,
            null,
            null,
            inspection,
            purchaseOrders,
            businessPartners,
            cancellationToken);

        var number = (await numbering.Allocate(
            new DocumentNumberRequest(
                QualityNumbers.Module,
                QualityNumbers.Nonconformance,
                inspection.LegalEntityId),
            cancellationToken)).Value;

        var quantity = inspection.Quantity ?? 1m;

        var nonconformance = new Nonconformance
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = inspection.LegalEntityId,
            ItemId = inspection.ItemId,
            InspectionId = inspection.Id,
            LotId = inspection.LotId,
            CharacteristicId = characteristic.Id,
            SampleNumber = sampleNumber,
            NonconformanceNumber = number,
            QuantityAffected = quantity,
            RemainingQuantity = quantity,
            Uom = inspection.Uom,
            ReasonCode = "CHARACTERISTIC_FAILED",
            Severity = QualityNonconformanceSeverities.Major,
            SourceType = QualityNonconformanceSourceTypes.Other,
            SupplierId = attribution.SupplierId,
            PurchaseOrderId = attribution.PurchaseOrderId,
            PurchaseOrderNumber = attribution.PurchaseOrderNumber,
            SupplierCode = attribution.SupplierCode,
            SupplierName = attribution.SupplierName,
            OwnerId = null,
            DueDate = null,
            Containment = null,
            Status = QualityStatuses.NonconformanceOpen,
            DetectedAt = now,
            CreatedAt = now,
            ClosedAt = null,
            CorrectionReasonCode = null,
            SuccessorNonconformanceId = null,
            VoidReason = null,
            VoidedAt = null,
            Version = 1,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
        };

        database.Nonconformances.Add(nonconformance);
        return (nonconformance, true);
    }

    private static (decimal? MeasuredValue, string Uom, string? Observation, bool Failed) ValidateMeasurement(
        CreateInspectionResultRequest body,
        InspectionCharacteristic characteristic)
    {
        var observation = (body.Observation ?? "").Trim();

        if (observation.Length > 512)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The observation may not exceed 512 characters.",
                new Dictionary<string, string> { ["observation"] = "At most 512 characters." });
        }

        var uom = (body.Uom ?? "").Trim();

        if (uom.Length == 0)
        {
            uom = characteristic.Uom;
        }

        if (!string.Equals(uom, characteristic.Uom, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_MEASUREMENT_INVALID,
                $"The characteristic {characteristic.Code} is measured in {characteristic.Uom}.",
                new Dictionary<string, string> { ["uom"] = characteristic.Uom });
        }

        if (!QualityCharacteristicTypes.IsNumeric(characteristic.CharacteristicType))
        {
            if (!string.IsNullOrWhiteSpace(body.MeasuredValue))
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_MEASUREMENT_INVALID,
                    $"The characteristic {characteristic.Code} is visual or attribute and records an observation, not a measured value.",
                    new Dictionary<string, string> { ["measuredValue"] = "Omit for a visual or attribute characteristic." });
            }

            if (observation.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_RESULT_VALUE_REQUIRED,
                    "A visual or attribute result requires an explicit observation.",
                    new Dictionary<string, string> { ["observation"] = "An observation is required." });
            }

            return (null, characteristic.Uom, observation, !body.Passed);
        }

        if (characteristic.LowerLimit is null || characteristic.UpperLimit is null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                $"The numeric characteristic {characteristic.Code} has no numeric limits.",
                new Dictionary<string, string> { ["characteristicCode"] = characteristic.Code });
        }

        if (string.IsNullOrWhiteSpace(body.MeasuredValue))
        {
            if (observation.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_RESULT_VALUE_REQUIRED,
                    "A result requires a measured value or an explicit observation.",
                    new Dictionary<string, string> { ["measuredValue"] = "A value or an observation is required." });
            }

            return (null, characteristic.Uom, observation, !body.Passed);
        }

        var raw = body.MeasuredValue.Trim();

        if (!decimal.TryParse(raw, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_MEASUREMENT_INVALID,
                "The measured value must be a decimal number.",
                new Dictionary<string, string> { ["measuredValue"] = "Decimal number." });
        }

        if (QualityMeasurement.DecimalPlaces(raw) > characteristic.Precision)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_MEASUREMENT_INVALID,
                $"The measured value carries more than {characteristic.Precision} decimal places.",
                new Dictionary<string, string>
                {
                    ["measuredValue"] = $"At most {characteristic.Precision} decimal places.",
                });
        }

        var rounded = Math.Round(value, characteristic.Precision, MidpointRounding.AwayFromZero);
        var withinLimits = QualityMeasurement.Passes(rounded, characteristic.LowerLimit.Value, characteristic.UpperLimit.Value);

        return (rounded, characteristic.Uom, observation.Length == 0 ? null : observation, !withinLimits || !body.Passed);
    }

    private static void AddNonconformanceRecordedOutbox(
        QualityDbContext database,
        Guid tenantId,
        Nonconformance nonconformance,
        DateTimeOffset now,
        string correlationId)
    {
        var nonconformanceEvent = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                nonconformanceEvent,
                "NonconformanceRecorded",
                new
                {
                    eventId = nonconformanceEvent,
                    tenantId,
                    occurredAt = now,
                    nonconformanceId = nonconformance.Id,
                    nonconformance.NonconformanceNumber,
                    nonconformance.InspectionId,
                    nonconformance.LotId,
                    nonconformance.CharacteristicId,
                    nonconformance.SampleNumber,
                    nonconformance.ItemId,
                    nonconformance.LegalEntityId,
                    nonconformance.QuantityAffected,
                    nonconformance.Uom,
                    nonconformance.ReasonCode,
                    nonconformance.Severity,
                    nonconformance.SourceType,
                    nonconformance.SupplierId,
                    nonconformance.SupplierCode,
                    nonconformance.SupplierName,
                    nonconformance.PurchaseOrderId,
                    nonconformance.PurchaseOrderNumber,
                    nonconformance.OwnerId,
                    nonconformance.DueDate,
                    nonconformance.Containment,
                    nonconformance.DetectedAt,
                    nonconformance.Status,
                },
                now,
                correlationId));
    }

    private static (DateOnly? From, DateOnly? To) Range(DateOnly? fromDate, DateOnly? toDate)
    {
        if (fromDate is { } start && toDate is { } end && start > end)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_HISTORY_RANGE_INVALID,
                "The from-date cannot follow the to-date.",
                new Dictionary<string, string>
                {
                    ["fromDate"] = start.ToString("yyyy-MM-dd"),
                    ["toDate"] = end.ToString("yyyy-MM-dd"),
                });
        }

        return (fromDate, toDate);
    }
}
