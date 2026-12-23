using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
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
    internal static async Task<IResult> AmendResult(
        Guid inspectionId,
        Guid resultId,
        AmendInspectionResultRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IUomConverter uomConverter,
        IPurchaseOrderReferenceReader purchaseOrders,
        IBusinessPartnerDirectory businessPartners,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var inspection = await InspectionViews.LockAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.InspectionRecord, inspection.LegalEntityId, cancellationToken);
        request.RequireVersion(inspection.Version);

        if (inspection.Status is not (QualityStatuses.InspectionPassed or QualityStatuses.InspectionFailed))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_AMENDMENT_NOT_ALLOWED,
                "Only a completed inspection can receive an amended result.",
                new Dictionary<string, string> { ["status"] = inspection.Status });
        }

        if (inspection.ReleasedQuantity > 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_AMENDMENT_NOT_ALLOWED,
                "A released inspection cannot be amended until its release is reversed.",
                new Dictionary<string, string>
                {
                    ["releasedQuantity"] = QualityFormat.Plain(inspection.ReleasedQuantity),
                });
        }

        var result = await database.InspectionResults
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.InspectionId == inspection.Id && x.Id == resultId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No inspection result matches the identifier.");

        var characteristic = await database.InspectionCharacteristics
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.RevisionId == inspection.PlanRevisionId
                    && x.Id == result.CharacteristicId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.QUALITY_CHARACTERISTIC_NOT_FOUND,
                "The result characteristic does not belong to the pinned plan revision.",
                new Dictionary<string, string> { ["characteristicCode"] = result.CharacteristicCode });

        var reason = Format.Text(
            body.Reason,
            "reason",
            500,
            true,
            RejectionCodes.QUALITY_AMENDMENT_REASON_REQUIRED);

        var (newMeasuredValue, newObservation, newPassed) = ResolveAmendment(body, characteristic, result);

        DateTimeOffset? inspectedAt = null;

        if (body.InspectedAt is { } suppliedInspectedAt)
        {
            if (suppliedInspectedAt == default)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "inspectedAt must be a valid timestamp when supplied.",
                    new Dictionary<string, string> { ["inspectedAt"] = "A valid ISO-8601 timestamp." });
            }

            inspectedAt = suppliedInspectedAt.ToUniversalTime();
        }

        var previousMeasuredValue = result.MeasuredValue;
        var previousObservation = result.Observation;
        var previousPassed = result.Passed;

        var updatedResult = result with
        {
            MeasuredValue = newMeasuredValue,
            Observation = newObservation,
            Passed = newPassed,
            RecordedAt = inspectedAt ?? result.RecordedAt,
        };

        database.Entry(result).CurrentValues.SetValues(updatedResult);

        var amendment = new InspectionResultAmendment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            InspectionId = inspection.Id,
            InspectionResultId = result.Id,
            Reason = reason,
            PreviousMeasuredValue = previousMeasuredValue,
            PreviousObservation = previousObservation,
            PreviousPassed = previousPassed,
            NewMeasuredValue = newMeasuredValue,
            NewObservation = newObservation,
            NewPassed = newPassed,
            AmendedByUserId = actorUserId,
            AmendedAt = now,
        };

        database.InspectionResultAmendments.Add(amendment);

        var otherResults = await database.InspectionResults
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.InspectionId == inspection.Id && x.Id != result.Id)
            .ToListAsync(cancellationToken);
        var anyFailed = otherResults.Any(x => !x.Passed) || !newPassed;
        var newStatus = anyFailed
            ? QualityStatuses.InspectionFailed
            : QualityStatuses.InspectionPassed;
        var priorStatus = inspection.Status;
        var priorVersion = inspection.Version;
        var updatedInspection = inspection with
        {
            Status = newStatus,
            Version = inspection.Version + 1,
        };

        database.Entry(inspection).CurrentValues.SetValues(updatedInspection);

        var existingNonconformance = await database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.InspectionId == inspection.Id
                && x.CharacteristicId == characteristic.Id
                && x.SampleNumber == result.SampleNumber)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        Nonconformance? failureNonconformance = existingNonconformance;
        var nonconformanceCreated = false;
        var nonconformanceLeftOpen = false;

        if (!newPassed)
        {
            (failureNonconformance, nonconformanceCreated) = await OpenFailureNonconformanceAsync(
                database,
                purchaseOrders,
                businessPartners,
                numbering,
                inspection,
                characteristic,
                result.SampleNumber,
                tenantId,
                actorUserId,
                correlationId,
                now,
                cancellationToken);
        }
        else if (existingNonconformance is not null && !previousPassed)
        {
            nonconformanceLeftOpen = true;
        }

        if (nonconformanceCreated && failureNonconformance is not null)
        {
            AddNonconformanceRecordedOutbox(
                database,
                tenantId,
                failureNonconformance,
                now,
                correlationId);
        }

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "InspectionResultAmended",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    amendmentId = amendment.Id,
                    inspectionId = inspection.Id,
                    inspection.InspectionNumber,
                    inspection.LegalEntityId,
                    inspection.ItemId,
                    inspection.LotId,
                    resultId = result.Id,
                    characteristicCode = result.CharacteristicCode,
                    sampleNumber = result.SampleNumber,
                    reason,
                    previousMeasuredValue,
                    previousObservation,
                    previousPassed,
                    newMeasuredValue,
                    newObservation,
                    newPassed,
                    priorStatus,
                    status = newStatus,
                    inspectionVersion = updatedInspection.Version,
                    amendedBy = actorUserId,
                    amendedAt = now,
                    nonconformanceId = failureNonconformance?.Id,
                    nonconformanceCreated,
                    nonconformanceLeftOpen,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "result-amended",
                "Inspection",
                inspection.Id,
                inspection.LegalEntityId,
                new
                {
                    measuredValue = previousMeasuredValue,
                    observation = previousObservation,
                    passed = previousPassed,
                    status = priorStatus,
                    version = priorVersion,
                },
                new
                {
                    amendmentId = amendment.Id,
                    resultId = result.Id,
                    characteristicCode = result.CharacteristicCode,
                    sampleNumber = result.SampleNumber,
                    reason,
                    measuredValue = newMeasuredValue,
                    observation = newObservation,
                    passed = newPassed,
                    status = newStatus,
                    version = updatedInspection.Version,
                }),
            cancellationToken);

        if (failureNonconformance is not null && nonconformanceCreated)
        {
            await auditTrail.Append(
                new AuditEntry(
                    "recorded",
                    "Nonconformance",
                    failureNonconformance.Id,
                    failureNonconformance.LegalEntityId,
                    null,
                    new
                    {
                        failureNonconformance.NonconformanceNumber,
                        failureNonconformance.InspectionId,
                        failureNonconformance.CharacteristicId,
                        failureNonconformance.SampleNumber,
                        failureNonconformance.QuantityAffected,
                        failureNonconformance.ReasonCode,
                    }),
                cancellationToken);
        }
        else if (failureNonconformance is not null && nonconformanceLeftOpen)
        {
            await auditTrail.Append(
                new AuditEntry(
                    "amendment-reviewed",
                    "Nonconformance",
                    failureNonconformance.Id,
                    failureNonconformance.LegalEntityId,
                    new { status = failureNonconformance.Status, previousPassed },
                    new
                    {
                        amendmentId = amendment.Id,
                        note = $"Result {result.CharacteristicCode} sample {result.SampleNumber} was amended to passed; the nonconformance remains {failureNonconformance.Status}.",
                        status = failureNonconformance.Status,
                    }),
                cancellationToken);
        }

        context.SetVersionHeader(updatedInspection.Version);
        return Results.Ok(await InspectionViews.LoadViewAsync(
            database,
            items,
            uomConverter,
            tenantId,
            updatedInspection,
            cancellationToken));
    }

    private static (decimal? MeasuredValue, string? Observation, bool Passed) ResolveAmendment(
        AmendInspectionResultRequest body,
        InspectionCharacteristic characteristic,
        InspectionResult existing)
    {
        var observationText = body.Observation is null
            ? existing.Observation ?? ""
            : body.Observation.Trim();

        if (observationText.Length > 512)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The observation may not exceed 512 characters.",
                new Dictionary<string, string> { ["observation"] = "At most 512 characters." });
        }

        var observation = observationText.Length == 0 ? null : observationText;
        var rawValue = body.MeasuredValue is null
            ? existing.MeasuredValue is { } existingValue
                ? QualityFormat.Plain(existingValue)
                : null
            : body.MeasuredValue.Trim();
        rawValue = string.IsNullOrEmpty(rawValue) ? null : rawValue;

        if (!QualityCharacteristicTypes.IsNumeric(characteristic.CharacteristicType))
        {
            if (rawValue is not null)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_MEASUREMENT_INVALID,
                    $"The characteristic {characteristic.Code} is visual or attribute and records an observation, not a measured value.",
                    new Dictionary<string, string> { ["measuredValue"] = "Omit for a visual or attribute characteristic." });
            }

            if (observation is null)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_RESULT_VALUE_REQUIRED,
                    "A visual or attribute result requires an explicit observation.",
                    new Dictionary<string, string> { ["observation"] = "An observation is required." });
            }

            return (null, observation, existing.Passed);
        }

        if (rawValue is null)
        {
            if (observation is null)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_RESULT_VALUE_REQUIRED,
                    "A result requires a measured value or an explicit observation.",
                    new Dictionary<string, string> { ["measuredValue"] = "A value or an observation is required." });
            }

            return (null, observation, existing.Passed);
        }

        if (!decimal.TryParse(rawValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_MEASUREMENT_INVALID,
                "The measured value must be a decimal number.",
                new Dictionary<string, string> { ["measuredValue"] = "Decimal number." });
        }

        if (QualityMeasurement.DecimalPlaces(rawValue) > characteristic.Precision)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_MEASUREMENT_INVALID,
                $"The measured value carries more than {characteristic.Precision} decimal places.",
                new Dictionary<string, string>
                {
                    ["measuredValue"] = $"At most {characteristic.Precision} decimal places.",
                });
        }

        if (characteristic.LowerLimit is null || characteristic.UpperLimit is null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                $"The numeric characteristic {characteristic.Code} has no numeric limits.",
                new Dictionary<string, string> { ["characteristicCode"] = characteristic.Code });
        }

        var rounded = Math.Round(value, characteristic.Precision, MidpointRounding.AwayFromZero);
        var passed = QualityMeasurement.Passes(rounded, characteristic.LowerLimit.Value, characteristic.UpperLimit.Value);
        return (rounded, observation, passed);
    }
}
