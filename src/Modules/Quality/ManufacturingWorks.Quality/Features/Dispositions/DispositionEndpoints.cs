using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Manufacturing;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

internal static class DispositionEndpoints
{
    internal static async Task<IResult> Create(
        Guid nonconformanceId,
        CreateDispositionRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockAvailabilityReader stockAvailability,
        IStockStatusApplier stockStatusApplier,
        IItemCatalog items,
        IAuditTrail auditTrail,
        IReworkProductionOrderCreator reworkProductionOrders,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var idempotencyKey = request.IdempotencyKey();
        var reworkRequest = body.ReworkProductionOrder;
        object fingerprintPayload = reworkRequest is null
            ? new
            {
                nonconformanceId,
                decision = body.Decision,
                appliesToStockStatus = body.AppliesToStockStatus,
                inspectionId = body.InspectionId,
                quantityValue = body.Quantity?.Value,
                quantityUom = body.Quantity?.Uom
            }
            : new
            {
                nonconformanceId,
                decision = body.Decision,
                appliesToStockStatus = body.AppliesToStockStatus,
                inspectionId = body.InspectionId,
                quantityValue = body.Quantity?.Value,
                quantityUom = body.Quantity?.Uom,
                reworkProductionOrder = new
                {
                    plannedStart = reworkRequest.PlannedStart,
                    plannedFinish = reworkRequest.PlannedFinish,
                    facilityId = reworkRequest.FacilityId,
                    outputItemId = reworkRequest.OutputItemId,
                    quantityValue = reworkRequest.Quantity?.Value,
                    quantityUom = reworkRequest.Quantity?.Uom
                }
            };
        var fingerprint = QualityRequest.Fingerprint(fingerprintPayload);
        var now = DateTimeOffset.UtcNow;

        var replay = await database.Dispositions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            await scopeAuthorizer.Demand(QualityPermissions.DispositionDecide, replay.LegalEntityId, cancellationToken);
            if (replay.NonconformanceId != nonconformanceId)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key is bound to another nonconformance.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another nonconformance." });
            }

            if (!string.IsNullOrEmpty(replay.RequestFingerprint)
                && !string.Equals(replay.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key was reused with a different request payload.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused with a different request payload." });
            }

            var current = await NonconformanceViews.FindAsync(database, tenantId, nonconformanceId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No nonconformance matches the identifier.");

            context.SetVersionHeader(current.Version);
            return Results.Ok(QualityDispositions.View(replay));
        }

        var decision = (body.Decision ?? "").Trim().ToLowerInvariant();

        if (!QualityDecisions.All.Contains(decision, StringComparer.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_INVALID,
                "A disposition is accept, reject, rework, return_to_supplier, or scrap.",
                new Dictionary<string, string> { ["decision"] = decision });
        }

        var targetStatus = QualityStockTransitions.EnsureTarget(body.AppliesToStockStatus);
        var expectedTarget = QualityStockTransitions.TargetFor(decision);

        if (!string.Equals(targetStatus, expectedTarget, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_TRANSITION_INVALID,
                $"The decision {decision} applies to {expectedTarget}, not {targetStatus}.",
                new Dictionary<string, string> { ["appliesToStockStatus"] = expectedTarget });
        }

        if (reworkRequest is not null && decision != QualityDecisions.Rework)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_INVALID,
                "Only a rework disposition can create a rework production order.",
                new Dictionary<string, string>
                {
                    ["reworkProductionOrder"] = "Allowed only when decision is rework."
                });
        }

        DateOnly reworkPlannedStart = default;
        DateOnly reworkPlannedFinish = default;

        if (reworkRequest is not null)
        {
            reworkPlannedStart = Format.EnsureDate(
                reworkRequest.PlannedStart,
                "reworkProductionOrder.plannedStart");
            reworkPlannedFinish = Format.EnsureDate(
                reworkRequest.PlannedFinish,
                "reworkProductionOrder.plannedFinish");

            if (reworkPlannedStart > reworkPlannedFinish)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "The rework production order planned start is later than its planned finish.",
                    new Dictionary<string, string>
                    {
                        ["reworkProductionOrder.plannedFinish"] = "On or after plannedStart."
                    });
            }
        }

        var (quantity, uom) = QualityFormat.ParsePositiveQuantity(body.Quantity, "quantity");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var nonconformance = await NonconformanceViews.LockAsync(database, tenantId, nonconformanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No nonconformance matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.DispositionDecide, nonconformance.LegalEntityId, cancellationToken);
        request.RequireVersion(nonconformance.Version);

        var inspectionId = body.InspectionId ?? nonconformance.InspectionId;

        if (nonconformance.InspectionId is { } pinnedInspection && inspectionId is { } resolvedInspectionId && pinnedInspection != resolvedInspectionId)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                "The disposition inspection does not match the nonconformance inspection.",
                new Dictionary<string, string> { ["inspectionId"] = pinnedInspection.ToString() });
        }

        Inspection? linkedInspection = null;

        if (inspectionId is { } presentInspectionId)
        {
            linkedInspection = await InspectionViews.FindAsync(database, tenantId, presentInspectionId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

            if (linkedInspection.ItemId != nonconformance.ItemId
                || linkedInspection.LegalEntityId != nonconformance.LegalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The inspection belongs to another item or legal entity.",
                    new Dictionary<string, string> { ["inspectionId"] = linkedInspection.Id.ToString() });
            }

            if (nonconformance.LotId is { } nonconformanceLot
                && linkedInspection.LotId is { } inspectionLot
                && nonconformanceLot != inspectionLot)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_DISPOSITION_REFERENCE_REQUIRED,
                    "The inspection lot does not match the nonconformance lot.",
                    new Dictionary<string, string>
                    {
                        ["lotId"] = nonconformanceLot.ToString(),
                        ["inspectionLotId"] = inspectionLot.ToString()
                    });
            }
        }

        var item = await items.Get(tenantId, nonconformance.ItemId, cancellationToken);

        if (item.Tracking.LotTracked
            && (nonconformance.LotId is null
                || (linkedInspection is not null && linkedInspection.LotId != nonconformance.LotId)))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_DISPOSITION_REFERENCE_REQUIRED,
                "A disposition of lot-tracked stock requires the matching nonconformance lot.",
                new Dictionary<string, string> { ["lotId"] = nonconformance.LotId?.ToString() ?? "missing" });
        }
        var converter = uomConverter;
        var baseQuantity = await QualityQuantity.ConvertAsync(converter, tenantId, item.ItemId, quantity, uom, item.BaseUom, cancellationToken);
        var deduction = await QualityQuantity.ConvertAsync(converter, tenantId, item.ItemId, baseQuantity, item.BaseUom, nonconformance.Uom, cancellationToken);

        if (reworkRequest is not null)
        {
            if (reworkRequest.OutputItemId is { } requestedOutputItemId
                && requestedOutputItemId != nonconformance.ItemId)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_REWORK_ORDER_MISMATCH,
                    "The rework production order item must match the nonconformance item.",
                    new Dictionary<string, string>
                    {
                        ["reworkProductionOrder.outputItemId"] = nonconformance.ItemId.ToString()
                    });
            }

            if (reworkRequest.Quantity is not null)
            {
                var (requestedReworkQuantity, requestedReworkUom) = QualityFormat.ParsePositiveQuantity(
                    reworkRequest.Quantity,
                    "reworkProductionOrder.quantity");
                var requestedReworkBase = await QualityQuantity.ConvertAsync(
                    converter,
                    tenantId,
                    item.ItemId,
                    requestedReworkQuantity,
                    requestedReworkUom,
                    item.BaseUom,
                    cancellationToken);

                if (Math.Round(requestedReworkBase, 6, MidpointRounding.AwayFromZero)
                    != Math.Round(baseQuantity, 6, MidpointRounding.AwayFromZero))
                {
                    throw new Rejection(
                        RejectionCodes.QUALITY_REWORK_ORDER_MISMATCH,
                        "The rework production order quantity must match the disposition quantity.",
                        new Dictionary<string, string>
                        {
                            ["reworkProductionOrder.quantity"] = QualityFormat.Plain(baseQuantity)
                        });
                }
            }
        }

        if (deduction > nonconformance.RemainingQuantity)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_EXCEEDS_QUANTITY,
                "The disposition exceeds the remaining quantity of the nonconformance.",
                new Dictionary<string, string>
                {
                    ["remainingQuantity"] = nonconformance.RemainingQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = deduction.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        if (nonconformance.Status != QualityStatuses.NonconformanceOpen
            || nonconformance.VoidedAt is not null
            || nonconformance.VoidReason is not null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                "A closed or voided nonconformance cannot receive another disposition.",
                new Dictionary<string, string> { ["status"] = nonconformance.Status });
        }

        var availability = await stockAvailability.Get(
            new StockAvailabilityQuery(
                nonconformance.LegalEntityId,
                nonconformance.ItemId,
                LotId: nonconformance.LotId),
            cancellationToken);

        var lines = Allocate(availability, baseQuantity, item.BaseUom, targetStatus, nonconformance.ItemId, StockStatuses.QualityHold);
        var deterministicKey = QualityRequest.DeterministicKey(tenantId, nonconformance.Id, idempotencyKey);
        ReworkProductionOrderResult? reworkOrder = null;

        if (reworkRequest is not null)
        {
            reworkOrder = await reworkProductionOrders.CreateAsync(
                new CreateReworkProductionOrderRequest(
                    nonconformance.LegalEntityId,
                    nonconformance.ItemId,
                    baseQuantity,
                    item.BaseUom,
                    reworkPlannedStart,
                    reworkPlannedFinish,
                    reworkRequest.FacilityId is { } facilityId && facilityId != Guid.Empty ? facilityId : null,
                    nonconformance.Id,
                    nonconformance.NonconformanceNumber,
                    $"Rework disposition for {nonconformance.NonconformanceNumber}.",
                    $"{deterministicKey}:rework"),
                cancellationToken);
        }

        var movement = await stockStatusApplier.ApplyDisposition(
            new DispositionRequest(
                deterministicKey,
                nonconformance.LegalEntityId,
                inspectionId,
                lines,
                nonconformance.Id),
            cancellationToken);

        var remaining = Math.Round(
            nonconformance.RemainingQuantity - deduction,
            6,
            MidpointRounding.AwayFromZero);
        var closed = remaining == 0;

        var disposition = new Disposition
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = nonconformance.LegalEntityId,
            NonconformanceId = nonconformance.Id,
            InspectionId = inspectionId,
            Decision = decision,
            TargetStatus = targetStatus,
            Quantity = deduction,
            Uom = nonconformance.Uom,
            DecidedByUserId = actorUserId,
            DecidedAt = now,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
            CorrelationId = correlationId,
            InventoryDispositionId = movement.StockDispositionId,
            InventoryPostingId = movement.PostingId,
            ReworkProductionOrderId = reworkOrder?.Id,
            ReworkProductionOrderNumber = reworkOrder?.OrderNumber
        };

        var priorRemaining = nonconformance.RemainingQuantity;
        var priorStatus = nonconformance.Status;
        var priorVersion = nonconformance.Version;

        var updated = nonconformance with
        {
            InspectionId = nonconformance.InspectionId ?? inspectionId,
            RemainingQuantity = remaining,
            Status = closed ? QualityStatuses.NonconformanceClosed : QualityStatuses.NonconformanceOpen,
            ClosedAt = closed ? now : nonconformance.ClosedAt,
            Version = nonconformance.Version + 1
        };

        database.Dispositions.Add(disposition);
        database.Entry(nonconformance).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "DispositionDecided",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    dispositionId = disposition.Id,
                    nonconformanceId = disposition.NonconformanceId,
                    inspectionId = disposition.InspectionId,
                    dispositionType = disposition.Decision,
                    disposition.Quantity,
                    disposition.Uom,
                    targetStockStatus = disposition.TargetStatus,
                    decidedBy = actorUserId,
                    decidedAt = now,
                    nonconformance.ItemId,
                    nonconformance.LegalEntityId,
                    nonconformance.LotId,
                    remainingQuantity = remaining,
                    nonconformanceStatus = updated.Status,
                    reworkProductionOrderId = reworkOrder?.Id,
                    reworkProductionOrderNumber = reworkOrder?.OrderNumber
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "disposition-applied",
                "Nonconformance",
                nonconformance.Id,
                nonconformance.LegalEntityId,
                new
                {
                    remainingQuantity = priorRemaining,
                    status = priorStatus,
                    version = priorVersion
                },
                new
                {
                    dispositionId = disposition.Id,
                    disposition.Decision,
                    disposition.TargetStatus,
                    disposition.Quantity,
                    remainingQuantity = remaining,
                    status = updated.Status,
                    reworkProductionOrderId = disposition.ReworkProductionOrderId,
                    reworkProductionOrderNumber = disposition.ReworkProductionOrderNumber
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(QualityDispositions.View(disposition));
    }

    internal static async Task<IResult> Release(
        Guid inspectionId,
        CreateDispositionRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockAvailabilityReader stockAvailability,
        IStockStatusApplier stockStatusApplier,
        IItemCatalog items,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = QualityRequest.Fingerprint(new
        {
            inspectionId,
            decision = body.Decision,
            appliesToStockStatus = body.AppliesToStockStatus,
            inspectionBodyId = body.InspectionId,
            quantityValue = body.Quantity?.Value,
            quantityUom = body.Quantity?.Uom
        });
        var now = DateTimeOffset.UtcNow;

        var replay = await database.Dispositions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            await scopeAuthorizer.Demand(QualityPermissions.DispositionDecide, replay.LegalEntityId, cancellationToken);
            if (replay.InspectionId != inspectionId
                || replay.NonconformanceId != Guid.Empty
                || replay.Decision != QualityDecisions.Accept
                || replay.TargetStatus != StockStatuses.Available)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key is bound to another disposition.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another disposition." });
            }

            if (!string.IsNullOrEmpty(replay.RequestFingerprint)
                && !string.Equals(replay.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key was reused with a different request payload.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused with a different request payload." });
            }

            var currentInspection = await InspectionViews.FindAsync(database, tenantId, inspectionId, cancellationToken);

            if (currentInspection is not null)
            {
                context.SetVersionHeader(currentInspection.Version);
            }

            return Results.Ok(QualityDispositions.View(replay));
        }

        var decision = (body.Decision ?? QualityDecisions.Accept).Trim().ToLowerInvariant();

        if (decision != QualityDecisions.Accept)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_INVALID,
                "A passed inspection can only be released to available stock.",
                new Dictionary<string, string> { ["decision"] = QualityDecisions.Accept });
        }

        var targetStatus = QualityStockTransitions.EnsureTarget(
            string.IsNullOrWhiteSpace(body.AppliesToStockStatus)
                ? StockStatuses.Available
                : body.AppliesToStockStatus);

        if (!string.Equals(targetStatus, StockStatuses.Available, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_TRANSITION_INVALID,
                "A passed inspection releases stock to available.",
                new Dictionary<string, string> { ["appliesToStockStatus"] = StockStatuses.Available });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var inspection = await InspectionViews.LockAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.DispositionDecide, inspection.LegalEntityId, cancellationToken);

        if (inspection.Status != QualityStatuses.InspectionPassed)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_PASSED,
                "Only a passed inspection can release held stock.",
                new Dictionary<string, string> { ["status"] = inspection.Status });
        }

        var expectedCharacteristicIds = await database.InspectionCharacteristics
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == inspection.PlanRevisionId)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var recordedResults = await database.InspectionResults
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.InspectionId == inspection.Id)
            .Select(x => new { x.CharacteristicId, x.SampleNumber, x.Passed })
            .ToListAsync(cancellationToken);
        var sampleCount = Math.Max(inspection.SampleCount, 1);
        var expectedPairs = expectedCharacteristicIds.Count * sampleCount;
        var sampleNumbers = Enumerable.Range(1, sampleCount).ToHashSet();
        var recordedPairs = recordedResults
            .Select(x => (x.CharacteristicId, x.SampleNumber))
            .ToHashSet();
        var completeResults = expectedCharacteristicIds.Count > 0
            && recordedResults.Count == expectedPairs
            && recordedPairs.Count == expectedPairs
            && recordedResults.All(x => sampleNumbers.Contains(x.SampleNumber))
            && expectedCharacteristicIds.All(id => sampleNumbers.All(sample => recordedPairs.Contains((id, sample))))
            && recordedResults.All(x => x.Passed);

        if (!completeResults)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_PASSED,
                "The inspection must have passed every expected characteristic and sample before release.",
                new Dictionary<string, string>
                {
                    ["expectedResults"] = expectedPairs.ToString(),
                    ["recordedResults"] = recordedResults.Count.ToString()
                });
        }

        var item = await items.Get(tenantId, inspection.ItemId, cancellationToken);

        if (item.Tracking.LotTracked && inspection.LotId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_DISPOSITION_REFERENCE_REQUIRED,
                "A release of lot-tracked stock requires the inspection lot.",
                new Dictionary<string, string> { ["lotId"] = "missing" });
        }

        if (inspection.Quantity is not { } inspectedQuantity)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                "The inspection has no inspected quantity to release.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });
        }

        var converter = uomConverter;
        var inspectedBase = await QualityQuantity.ConvertAsync(converter, tenantId, item.ItemId, inspectedQuantity, inspection.Uom, item.BaseUom, cancellationToken);
        var remainingBase = Math.Round(inspectedBase - inspection.ReleasedQuantity, 6, MidpointRounding.AwayFromZero);

        if (remainingBase <= 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_ALREADY_RELEASED,
                "The inspection has already released its stock to available.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });
        }

        decimal baseQuantity;

        if (body.Quantity is null)
        {
            baseQuantity = remainingBase;
        }
        else
        {
            var (quantity, uom) = QualityFormat.ParsePositiveQuantity(body.Quantity, "quantity");
            baseQuantity = await QualityQuantity.ConvertAsync(converter, tenantId, item.ItemId, quantity, uom, item.BaseUom, cancellationToken);
        }

        if (baseQuantity > remainingBase)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_EXCEEDS_QUANTITY,
                "The release exceeds the remaining inspected quantity.",
                new Dictionary<string, string>
                {
                    ["remainingQuantity"] = remainingBase.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["releasedQuantity"] = inspection.ReleasedQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["inspectedQuantity"] = inspectedBase.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = baseQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        var availability = await stockAvailability.Get(
            new StockAvailabilityQuery(
                inspection.LegalEntityId,
                inspection.ItemId,
                LotId: inspection.LotId),
            cancellationToken);

        var lines = Allocate(availability, baseQuantity, item.BaseUom, StockStatuses.Available, inspection.ItemId, StockStatuses.QualityHold);
        var deterministicKey = QualityRequest.DeterministicKey(tenantId, inspection.Id, idempotencyKey);

        var movement = await stockStatusApplier.ApplyDisposition(
            new DispositionRequest(
                deterministicKey,
                inspection.LegalEntityId,
                inspection.Id,
                lines,
                null),
            cancellationToken);

        var disposition = new Disposition
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = inspection.LegalEntityId,
            NonconformanceId = Guid.Empty,
            InspectionId = inspection.Id,
            Decision = QualityDecisions.Accept,
            TargetStatus = StockStatuses.Available,
            Quantity = baseQuantity,
            Uom = item.BaseUom,
            DecidedByUserId = actorUserId,
            DecidedAt = now,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
            CorrelationId = correlationId,
            InventoryDispositionId = movement.StockDispositionId,
            InventoryPostingId = movement.PostingId
        };

        database.Dispositions.Add(disposition);

        var newReleased = Math.Round(inspection.ReleasedQuantity + baseQuantity, 6, MidpointRounding.AwayFromZero);
        var fullyReleased = newReleased >= inspectedBase;
        var priorReleasedQuantity = inspection.ReleasedQuantity;
        var priorVersion = inspection.Version;
        var updatedInspection = inspection with
        {
            ReleasedQuantity = newReleased,
            Version = inspection.Version + 1
        };

        database.Entry(inspection).CurrentValues.SetValues(updatedInspection);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "InspectionReleased",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    dispositionId = disposition.Id,
                    inspectionId = inspection.Id,
                    inspection.InspectionNumber,
                    inspection.ItemId,
                    inspection.LegalEntityId,
                    inspection.LotId,
                    quantity = baseQuantity,
                    uom = item.BaseUom,
                    releasedQuantity = newReleased,
                    remainingQuantity = Math.Round(inspectedBase - newReleased, 6, MidpointRounding.AwayFromZero),
                    fullyReleased,
                    targetStatus = StockStatuses.Available,
                    releasedBy = actorUserId
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "inspection-released",
                "Inspection",
                inspection.Id,
                inspection.LegalEntityId,
                new { releasedQuantity = priorReleasedQuantity, version = priorVersion },
                new
                {
                    dispositionId = disposition.Id,
                    quantity = baseQuantity,
                    releasedQuantity = newReleased,
                    inspectedQuantity = inspectedBase,
                    fullyReleased,
                    uom = item.BaseUom,
                    targetStatus = StockStatuses.Available
                }),
            cancellationToken);

        context.SetVersionHeader(updatedInspection.Version);
        return Results.Ok(QualityDispositions.View(disposition));
    }

    internal static async Task<IResult> ReverseRelease(
        Guid inspectionId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockAvailabilityReader stockAvailability,
        IStockStatusApplier stockStatusApplier,
        IItemCatalog items,
        IUomConverter uomConverter,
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
        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = QualityRequest.Fingerprint(new { inspectionId });
        var now = DateTimeOffset.UtcNow;

        var replay = await database.Dispositions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            await scopeAuthorizer.Demand(QualityPermissions.DispositionDecide, replay.LegalEntityId, cancellationToken);
            if (replay.InspectionId != inspectionId || replay.Decision != QualityDecisions.ReverseRelease)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key is bound to another disposition.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another disposition." });
            }

            if (!string.IsNullOrEmpty(replay.RequestFingerprint)
                && !string.Equals(replay.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key was reused with a different request payload.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused with a different request payload." });
            }

            var currentInspection = await InspectionViews.FindAsync(database, tenantId, inspectionId, cancellationToken);

            if (currentInspection is not null)
            {
                context.SetVersionHeader(currentInspection.Version);
            }

            return Results.Ok(QualityDispositions.View(replay));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var inspection = await InspectionViews.LockAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.DispositionDecide, inspection.LegalEntityId, cancellationToken);

        if (inspection.Status != QualityStatuses.InspectionPassed)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_PASSED,
                "Only a passed inspection can reverse a release.",
                new Dictionary<string, string> { ["status"] = inspection.Status });
        }

        var accepts = await database.Dispositions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.InspectionId == inspection.Id
                && x.NonconformanceId == Guid.Empty
                && x.Decision == QualityDecisions.Accept
                && x.TargetStatus == StockStatuses.Available)
            .OrderByDescending(x => x.DecidedAt)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
        var reversedReleaseIds = await database.Dispositions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.InspectionId == inspection.Id
                && x.Decision == QualityDecisions.ReverseRelease
                && x.ReversalOfDispositionId != null)
            .Select(x => x.ReversalOfDispositionId!.Value)
            .ToListAsync(cancellationToken);
        var reversedSet = reversedReleaseIds.ToHashSet();
        var release = accepts.FirstOrDefault(x => x.ReversedAt == null && !reversedSet.Contains(x.Id))
            ?? throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_RELEASED,
                "The inspection has no active release to reverse.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });

        var item = await items.Get(tenantId, inspection.ItemId, cancellationToken);

        if (item.Tracking.LotTracked && inspection.LotId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_DISPOSITION_REFERENCE_REQUIRED,
                "A release reversal of lot-tracked stock requires the inspection lot.",
                new Dictionary<string, string> { ["lotId"] = "missing" });
        }

        var remainingReleased = Math.Round(inspection.ReleasedQuantity, 6, MidpointRounding.AwayFromZero);

        if (remainingReleased <= 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_RELEASED,
                "The inspection has no released quantity left to reverse.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });
        }

        var releasedBase = await QualityQuantity.ConvertAsync(
            uomConverter,
            tenantId,
            item.ItemId,
            release.Quantity,
            release.Uom,
            item.BaseUom,
            cancellationToken);
        var reverseQuantity = Math.Min(releasedBase, remainingReleased);

        if (reverseQuantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_RELEASED,
                "The inspection has no released quantity left to reverse.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });
        }

        var newReleased = Math.Max(
            0m,
            Math.Round(remainingReleased - reverseQuantity, 6, MidpointRounding.AwayFromZero));
        var priorReleasedQuantity = inspection.ReleasedQuantity;
        var priorVersion = inspection.Version;
        var updatedInspection = inspection with
        {
            ReleasedQuantity = newReleased,
            Version = inspection.Version + 1
        };
        database.Entry(inspection).CurrentValues.SetValues(updatedInspection);
        var availability = await stockAvailability.Get(
            new StockAvailabilityQuery(
                inspection.LegalEntityId,
                inspection.ItemId,
                LotId: inspection.LotId),
            cancellationToken);
        var lines = Allocate(
            availability,
            reverseQuantity,
            item.BaseUom,
            StockStatuses.QualityHold,
            inspection.ItemId,
            StockStatuses.Available);
        var deterministicKey = QualityRequest.DeterministicKey(tenantId, inspection.Id, idempotencyKey);

        var movement = await stockStatusApplier.ApplyDisposition(
            new DispositionRequest(
                deterministicKey,
                inspection.LegalEntityId,
                inspection.Id,
                lines,
                null),
            cancellationToken);

        var reversal = new Disposition
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = inspection.LegalEntityId,
            NonconformanceId = Guid.Empty,
            InspectionId = inspection.Id,
            Decision = QualityDecisions.ReverseRelease,
            TargetStatus = QualityStockTransitions.QualityHold,
            Quantity = reverseQuantity,
            Uom = item.BaseUom,
            DecidedByUserId = actorUserId,
            DecidedAt = now,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
            ReversalOfDispositionId = release.Id,
            CorrelationId = correlationId,
            InventoryDispositionId = movement.StockDispositionId,
            InventoryPostingId = movement.PostingId
        };

        database.Dispositions.Add(reversal);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "InspectionReleaseReversed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    dispositionId = reversal.Id,
                    releaseDispositionId = release.Id,
                    inspectionId = inspection.Id,
                    inspection.InspectionNumber,
                    inspection.ItemId,
                    inspection.LegalEntityId,
                    inspection.LotId,
                    quantity = reverseQuantity,
                    uom = item.BaseUom,
                    releasedQuantity = newReleased,
                    restoredStatus = QualityStockTransitions.QualityHold,
                    reversedBy = actorUserId
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "inspection-release-reversed",
                "Inspection",
                inspection.Id,
                inspection.LegalEntityId,
                new
                {
                    releaseDispositionId = release.Id,
                    quantity = release.Quantity,
                    uom = release.Uom,
                    releasedQuantity = priorReleasedQuantity,
                    version = priorVersion
                },
                new
                {
                    reversalDispositionId = reversal.Id,
                    quantity = reverseQuantity,
                    uom = item.BaseUom,
                    releasedQuantity = newReleased,
                    restoredStatus = QualityStockTransitions.QualityHold,
                    inventoryDispositionId = movement.StockDispositionId,
                    inventoryPostingId = movement.PostingId
                }),
            cancellationToken);

        context.SetVersionHeader(updatedInspection.Version);
        return Results.Ok(QualityDispositions.View(reversal));
    }

    private static List<DispositionLine> Allocate(
        IReadOnlyList<StockAvailability> availability,
        decimal quantity,
        string baseUom,
        string targetStatus,
        Guid itemId,
        string sourceStatus)
    {
        var lines = new List<DispositionLine>();
        var remaining = quantity;

        decimal QuantityOf(StockAvailability row) =>
            sourceStatus == StockStatuses.Available ? row.Available : row.QualityHeld;

        if (availability.Any(x => x.SerialId is not null && QuantityOf(x) > 0)
            && quantity != decimal.Truncate(quantity))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                "A disposition of serial-tracked stock requires a whole quantity.",
                new Dictionary<string, string> { ["quantity"] = "Whole number." });
        }

        foreach (var row in availability
                     .Where(x => QuantityOf(x) > 0)
                     .OrderBy(x => x.WarehouseId)
                     .ThenBy(x => x.StorageLocationId)
                     .ThenBy(x => x.LotId?.ToString("N") ?? "", StringComparer.Ordinal)
                     .ThenBy(x => x.SerialId?.ToString("N") ?? "", StringComparer.Ordinal))
        {
            if (remaining <= 0)
            {
                break;
            }

            var take = Math.Min(QuantityOf(row), remaining);

            if (row.SerialId is not null)
            {
                take = Math.Min(1m, remaining);
            }

            take = Math.Round(take, 6, MidpointRounding.AwayFromZero);

            if (take <= 0)
            {
                continue;
            }

            lines.Add(new DispositionLine(
                row.ItemId,
                row.WarehouseId,
                row.StorageLocationId,
                take,
                baseUom,
                targetStatus,
                row.LotId,
                row.SerialId,
                row.Ownership,
                row.OwnerPartyId));

            remaining = Math.Round(remaining - take, 6, MidpointRounding.AwayFromZero);
        }

        if (remaining > 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                sourceStatus == StockStatuses.Available
                    ? "The requested quantity exceeds the available stock."
                    : "The requested quantity exceeds the quality-held stock.",
                new Dictionary<string, string>
                {
                    ["itemId"] = itemId.ToString(),
                    ["requested"] = quantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["unallocated"] = remaining.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        return lines;
    }

}
