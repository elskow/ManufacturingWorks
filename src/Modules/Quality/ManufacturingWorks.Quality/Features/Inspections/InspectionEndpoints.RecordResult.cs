using ManufacturingWorks.Contracts;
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
    internal static async Task<IResult> RecordResult(
        Guid inspectionId,
        CreateInspectionResultRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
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

        var characteristicCode = Format.Text(
            body.CharacteristicCode,
            "characteristicCode",
            32,
            true,
            "PLATFORM_SETTING_VALUE_INVALID").ToUpperInvariant();

        await QualityReasonCodes.EnsureSeededAsync(database, tenantId, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var inspection = await InspectionViews.LockAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.InspectionRecord, inspection.LegalEntityId, cancellationToken);
        var expectedVersion = QualityRequest.ReadVersion(request);

        var sampleCount = Math.Max(inspection.SampleCount, 1);
        var sampleNumber = body.SampleNumber ?? 1;

        if (sampleNumber < 1 || sampleNumber > sampleCount)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SAMPLE_NOT_FOUND,
                $"Sample {sampleNumber} does not exist for this inspection.",
                new Dictionary<string, string> { ["sampleNumber"] = $"1 to {sampleCount}." });
        }

        var revision = await QualityPlans.FindRevisionAsync(
            database,
            tenantId,
            inspection.InspectionPlanId,
            inspection.PlanRevisionId,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.QUALITY_PLAN_NOT_ACTIVE,
                "The pinned inspection plan revision no longer exists.",
                new Dictionary<string, string> { ["planRevisionId"] = inspection.PlanRevisionId.ToString() });

        var characteristics = await database.InspectionCharacteristics
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ToListAsync(cancellationToken);

        var characteristic = characteristics.FirstOrDefault(
            x => string.Equals(x.Code, characteristicCode, StringComparison.OrdinalIgnoreCase))
            ?? throw new Rejection(
                RejectionCodes.QUALITY_CHARACTERISTIC_NOT_FOUND,
                "No characteristic of the pinned revision carries this code.",
                new Dictionary<string, string> { ["characteristicCode"] = characteristicCode });

        var existing = await database.InspectionResults
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.InspectionId == inspection.Id)
            .ToListAsync(cancellationToken);

        if (expectedVersion != inspection.Version)
        {
            var replay = await TryReplayResultAsync(
                database,
                items,
                tenantId,
                inspection,
                characteristic,
                existing,
                body,
                sampleNumber,
                expectedVersion,
                characteristics.Count,
                context,
                cancellationToken);

            if (replay is not null)
            {
                return replay;
            }

            request.RequireVersion(inspection.Version);
        }

        if (existing.Any(x => x.CharacteristicId == characteristic.Id && x.SampleNumber == sampleNumber))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_RESULT_ALREADY_RECORDED,
                "A result already exists for this characteristic and sample.",
                new Dictionary<string, string>
                {
                    ["characteristicCode"] = characteristicCode,
                    ["sampleNumber"] = sampleNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
        }

        if (inspection.Status is not (QualityStatuses.InspectionPending or QualityStatuses.InspectionInProgress))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_CLOSED,
                "A completed inspection cannot receive further results.",
                new Dictionary<string, string> { ["status"] = inspection.Status });
        }

        var (measuredValue, uom, observation, failed) = ValidateMeasurement(body, characteristic);

        MeasurementEquipment? equipment = null;

        if (body.EquipmentId is { } equipmentId)
        {
            if (equipmentId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "equipmentId is required when supplied.",
                    new Dictionary<string, string> { ["equipmentId"] = "A measuring equipment identifier is required." });
            }

            equipment = await database.MeasurementEquipment
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == equipmentId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No measuring equipment matches the identifier.");

            EquipmentRules.EnsureCalibrationCovers(equipment, inspection.LegalEntityId, now);
        }

        var result = new InspectionResult
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            InspectionId = inspection.Id,
            CharacteristicId = characteristic.Id,
            SampleNumber = sampleNumber,
            CharacteristicCode = characteristic.Code,
            MeasuredValue = measuredValue,
            Uom = uom,
            Observation = observation,
            Passed = !failed,
            RecordedAt = now,
            RecordedByUserId = actorUserId,
            EquipmentId = equipment?.Id,
        };

        var priorStatus = inspection.Status;
        var priorVersion = inspection.Version;

        database.InspectionResults.Add(result);

        var completed = existing.Count + 1 == characteristics.Count * sampleCount;
        var anyFailed = failed || existing.Any(x => !x.Passed);
        var status = completed
            ? anyFailed
                ? QualityStatuses.InspectionFailed
                : QualityStatuses.InspectionPassed
            : QualityStatuses.InspectionInProgress;

        var updated = inspection with
        {
            Status = status,
            InspectorId = actorUserId,
            CompletedAt = completed ? now : inspection.CompletedAt,
            Version = inspection.Version + 1,
        };

        database.Entry(inspection).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();
        Nonconformance? failureNonconformance = null;
        var nonconformanceCreated = false;

        if (failed)
        {
            (failureNonconformance, nonconformanceCreated) = await OpenFailureNonconformanceAsync(
                database,
                purchaseOrders,
                businessPartners,
                numbering,
                inspection,
                characteristic,
                sampleNumber,
                tenantId,
                actorUserId,
                correlationId,
                now,
                cancellationToken);
        }

        if (nonconformanceCreated && failureNonconformance is not null)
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
                        nonconformanceId = failureNonconformance.Id,
                        failureNonconformance.NonconformanceNumber,
                        failureNonconformance.InspectionId,
                        failureNonconformance.LotId,
                        failureNonconformance.CharacteristicId,
                        failureNonconformance.SampleNumber,
                        failureNonconformance.ItemId,
                        failureNonconformance.LegalEntityId,
                        failureNonconformance.QuantityAffected,
                        failureNonconformance.Uom,
                        failureNonconformance.ReasonCode,
                        failureNonconformance.Severity,
                        failureNonconformance.SourceType,
                        failureNonconformance.SupplierId,
                        failureNonconformance.SupplierCode,
                        failureNonconformance.SupplierName,
                        failureNonconformance.PurchaseOrderId,
                        failureNonconformance.PurchaseOrderNumber,
                        failureNonconformance.OwnerId,
                        failureNonconformance.DueDate,
                        failureNonconformance.Containment,
                        failureNonconformance.DetectedAt,
                        failureNonconformance.Status,
                    },
                    now,
                    correlationId));
        }

        var failedCharacteristicCodes = existing
            .Where(x => !x.Passed)
            .Select(x => x.CharacteristicCode)
            .Concat(failed ? [characteristic.Code] : [])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                completed ? "InspectionCompleted" : "InspectionResultRecorded",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    inspectionId = inspection.Id,
                    inspection.InspectionNumber,
                    inspection.SourceType,
                    inspection.SourceEventId,
                    inspection.SourceDocumentId,
                    inspection.LegalEntityId,
                    inspection.ItemId,
                    inspection.LotId,
                    inspection.PlanRevisionId,
                    sampleNumber,
                    sampleCount,
                    status,
                    failedCharacteristicCodes,
                    characteristicCode = characteristic.Code,
                    measuredValue,
                    uom,
                    observation,
                    passed = !failed,
                    inspectorId = actorUserId,
                    completedAt = updated.CompletedAt,
                    nonconformanceId = failureNonconformance?.Id,
                    nonconformanceCharacteristicId = failureNonconformance?.CharacteristicId,
                    nonconformanceSampleNumber = failureNonconformance?.SampleNumber,
                    equipmentId = equipment?.Id,
                    equipmentCode = equipment?.Code,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                completed ? anyFailed ? "failed" : "passed" : "result-recorded",
                "Inspection",
                inspection.Id,
                inspection.LegalEntityId,
                new { status = priorStatus, version = priorVersion },
                new { status, characteristicCode, sampleNumber, passed = !failed }),
            cancellationToken);

        if (failureNonconformance is not null)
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

        var item = await items.Get(tenantId, updated.ItemId, cancellationToken);
        var resultRows = existing.Append(result).ToList();
        var equipmentCodes = await InspectionViews.EquipmentCodesAsync(
            database,
            tenantId,
            resultRows,
            cancellationToken);
        context.SetVersionHeader(updated.Version);

        return Results.Ok(InspectionViews.View(
            updated,
            resultRows,
            characteristics.Count,
            baseUom: item.BaseUom,
            equipmentCodes: equipmentCodes));
    }

    private static async Task<IResult?> TryReplayResultAsync(
        QualityDbContext database,
        IItemCatalog items,
        Guid tenantId,
        Inspection inspection,
        InspectionCharacteristic characteristic,
        IReadOnlyList<InspectionResult> existing,
        CreateInspectionResultRequest body,
        int sampleNumber,
        int expectedVersion,
        int expectedCharacteristics,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (expectedVersion != inspection.Version - 1
            || inspection.Version != existing.Count + 1
            || expectedVersion != existing.Count)
        {
            return null;
        }

        var recorded = existing.FirstOrDefault(x => x.CharacteristicId == characteristic.Id && x.SampleNumber == sampleNumber);

        if (recorded is null)
        {
            return null;
        }

        var (measuredValue, uom, observation, failed) = ValidateMeasurement(body, characteristic);
        var matches = recorded.MeasuredValue == measuredValue
            && string.Equals(recorded.Uom, uom, StringComparison.Ordinal)
            && string.Equals(recorded.Observation, observation, StringComparison.Ordinal)
            && recorded.Passed == !failed
            && recorded.EquipmentId == body.EquipmentId;

        if (!matches)
        {
            return null;
        }

        var item = await items.Get(tenantId, inspection.ItemId, cancellationToken);
        var equipmentCodes = await InspectionViews.EquipmentCodesAsync(
            database,
            tenantId,
            existing,
            cancellationToken);
        context.SetVersionHeader(inspection.Version);
        return Results.Ok(InspectionViews.View(
            inspection,
            existing,
            expectedCharacteristics,
            baseUom: item.BaseUom,
            equipmentCodes: equipmentCodes));
    }
}
