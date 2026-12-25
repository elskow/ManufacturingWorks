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

internal static partial class DispositionEndpoints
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
                    "Idempotency-Key",
                    "Reused for another nonconformance.");
            }

            if (!string.IsNullOrEmpty(replay.RequestFingerprint)
                && !string.Equals(replay.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key was reused with a different request payload.",
                    "Idempotency-Key",
                    "Reused with a different request payload.");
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
                "decision",
                decision);
        }

        var targetStatus = QualityStockTransitions.EnsureTarget(body.AppliesToStockStatus);
        var expectedTarget = QualityStockTransitions.TargetFor(decision);

        if (!string.Equals(targetStatus, expectedTarget, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_TRANSITION_INVALID,
                $"The decision {decision} applies to {expectedTarget}, not {targetStatus}.",
                "appliesToStockStatus",
                expectedTarget);
        }

        if (reworkRequest is not null && decision != QualityDecisions.Rework)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_INVALID,
                "Only a rework disposition can create a rework production order.",
                "reworkProductionOrder",
                "Allowed only when decision is rework.");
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
                    "reworkProductionOrder.plannedFinish",
                    "On or after plannedStart.");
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
                "inspectionId",
                pinnedInspection.ToString());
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
                    "inspectionId",
                    linkedInspection.Id.ToString());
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
                "lotId",
                nonconformance.LotId?.ToString() ?? "missing");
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
                    "reworkProductionOrder.outputItemId",
                    nonconformance.ItemId.ToString());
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
                        "reworkProductionOrder.quantity",
                        QualityFormat.Plain(baseQuantity));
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
                "status",
                nonconformance.Status);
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

        QualityOutbox.Publish(
            database,
            tenantId,
            "DispositionDecided",
            eventId => new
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
            correlationId);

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
}
