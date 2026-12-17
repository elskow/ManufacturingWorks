using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static class DispositionEndpoints
{
    internal static async Task<IResult> Create(
        Guid nonconformanceId,
        CreateDispositionRequest body,
        QualityDbContext database,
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
        session.Demand(QualityPermissions.Inspect);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var idempotencyKey = request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;

        var replay = await database.Dispositions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            if (replay.NonconformanceId != nonconformanceId)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key is bound to another nonconformance.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another nonconformance." });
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

        var (quantity, uom) = QualityFormat.ParsePositiveQuantity(body.Quantity, "quantity");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var nonconformance = await NonconformanceViews.LockAsync(database, tenantId, nonconformanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No nonconformance matches the identifier.");

        request.RequireVersion(nonconformance.Version);

        var inspectionId = body.InspectionId ?? nonconformance.InspectionId;

        if (inspectionId is not { } resolvedInspectionId)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_REFERENCE_REQUIRED,
                "A disposition requires an inspection reference.",
                new Dictionary<string, string> { ["inspectionId"] = "Required." });
        }

        if (nonconformance.InspectionId is { } pinnedInspection && pinnedInspection != resolvedInspectionId)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                "The disposition inspection does not match the nonconformance inspection.",
                new Dictionary<string, string> { ["inspectionId"] = pinnedInspection.ToString() });
        }

        var inspection = await InspectionViews.FindAsync(database, tenantId, resolvedInspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        if (inspection.ItemId != nonconformance.ItemId
            || inspection.LegalEntityId != nonconformance.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                "The inspection belongs to another item or legal entity.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });
        }

        var item = await items.Get(nonconformance.ItemId, cancellationToken);
        var converter = uomConverter;
        var baseQuantity = await ConvertAsync(converter, item.ItemId, quantity, uom, item.BaseUom, cancellationToken);
        var deduction = await ConvertAsync(converter, item.ItemId, baseQuantity, item.BaseUom, nonconformance.Uom, cancellationToken);

        if (deduction > nonconformance.RemainingQuantity)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_EXCEEDS_QUANTITY,
                "The disposition exceeds the remaining quantity of the nonconformance.",
                new Dictionary<string, string>
                {
                    ["remainingQuantity"] = nonconformance.RemainingQuantity.ToString("0.000000"),
                    ["requested"] = deduction.ToString("0.000000"),
                });
        }

        if (nonconformance.Status != QualityStatuses.NonconformanceOpen)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                "A closed nonconformance cannot receive another disposition.",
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

        var movement = await stockStatusApplier.ApplyDisposition(
            new DispositionRequest(
                deterministicKey,
                nonconformance.LegalEntityId,
                inspection.Id,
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
            InspectionId = inspection.Id,
            Decision = decision,
            TargetStatus = targetStatus,
            Quantity = deduction,
            Uom = nonconformance.Uom,
            DecidedByUserId = actorUserId,
            DecidedAt = now,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
            InventoryDispositionId = movement.StockDispositionId,
            InventoryPostingId = movement.PostingId,
        };

        var priorRemaining = nonconformance.RemainingQuantity;
        var priorStatus = nonconformance.Status;
        var priorVersion = nonconformance.Version;

        var updated = nonconformance with
        {
            InspectionId = nonconformance.InspectionId ?? inspection.Id,
            RemainingQuantity = remaining,
            Status = closed ? QualityStatuses.NonconformanceClosed : QualityStatuses.NonconformanceOpen,
            ClosedAt = closed ? now : nonconformance.ClosedAt,
            Version = nonconformance.Version + 1,
        };

        database.Dispositions.Add(disposition);
        database.Entry(nonconformance).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "DispositionApplied",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    dispositionId = disposition.Id,
                    disposition.NonconformanceId,
                    disposition.InspectionId,
                    disposition.Decision,
                    disposition.TargetStatus,
                    disposition.Quantity,
                    disposition.Uom,
                    nonconformance.ItemId,
                    nonconformance.LegalEntityId,
                    nonconformance.LotId,
                    remainingQuantity = remaining,
                    nonconformanceStatus = updated.Status,
                    determinedBy = actorUserId,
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
                    version = priorVersion,
                },
                new
                {
                    dispositionId = disposition.Id,
                    disposition.Decision,
                    disposition.TargetStatus,
                    disposition.Quantity,
                    remainingQuantity = remaining,
                    status = updated.Status,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(QualityDispositions.View(disposition));
    }

    internal static async Task<IResult> Release(
        Guid inspectionId,
        CreateDispositionRequest body,
        QualityDbContext database,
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
        session.Demand(QualityPermissions.Inspect);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var idempotencyKey = request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;

        var replay = await database.Dispositions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            if (replay.InspectionId != inspectionId
                || replay.NonconformanceId != Guid.Empty
                || replay.Decision != QualityDecisions.Accept)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key is bound to another disposition.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another disposition." });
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

        if (inspection.Status != QualityStatuses.InspectionPassed)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_PASSED,
                "Only a passed inspection can release held stock.",
                new Dictionary<string, string> { ["status"] = inspection.Status });
        }

        var alreadyReleased = await database.Dispositions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.InspectionId == inspection.Id
                    && x.NonconformanceId == Guid.Empty
                    && x.Decision == QualityDecisions.Accept
                    && x.TargetStatus == StockStatuses.Available
                    && x.ReversedAt == null,
                cancellationToken);

        if (alreadyReleased)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_ALREADY_RELEASED,
                "The inspection has already released its stock to available.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });
        }

        decimal quantity;
        string uom;

        if (body.Quantity is null && inspection.Quantity is { } inspected)
        {
            quantity = inspected;
            uom = inspection.Uom;
        }
        else
        {
            (quantity, uom) = QualityFormat.ParsePositiveQuantity(body.Quantity, "quantity");
        }

        var item = await items.Get(inspection.ItemId, cancellationToken);
        var converter = uomConverter;
        var baseQuantity = await ConvertAsync(converter, item.ItemId, quantity, uom, item.BaseUom, cancellationToken);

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
            CorrelationId = correlationId,
            InventoryDispositionId = movement.StockDispositionId,
            InventoryPostingId = movement.PostingId,
        };

        database.Dispositions.Add(disposition);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                    targetStatus = StockStatuses.Available,
                    releasedBy = actorUserId,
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
                null,
                new
                {
                    dispositionId = disposition.Id,
                    quantity = baseQuantity,
                    uom = item.BaseUom,
                    targetStatus = StockStatuses.Available,
                }),
            cancellationToken);

        return Results.Ok(QualityDispositions.View(disposition));
    }

    internal static async Task<IResult> ReverseRelease(
        Guid inspectionId,
        QualityDbContext database,
        IStockAvailabilityReader stockAvailability,
        IStockStatusApplier stockStatusApplier,
        IItemCatalog items,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Inspect);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var idempotencyKey = request.IdempotencyKey();
        var now = DateTimeOffset.UtcNow;

        var replay = await database.Dispositions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            if (replay.InspectionId != inspectionId || replay.Decision != QualityDecisions.ReverseRelease)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_DISPOSITION_REJECTED,
                    "The idempotency key is bound to another disposition.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another disposition." });
            }

            return Results.Ok(QualityDispositions.View(replay));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var inspection = await InspectionViews.LockAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        if (inspection.Status != QualityStatuses.InspectionPassed)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_PASSED,
                "Only a passed inspection can reverse a release.",
                new Dictionary<string, string> { ["status"] = inspection.Status });
        }

        var release = await database.Dispositions
            .Where(x => x.TenantId == tenantId
                && x.InspectionId == inspection.Id
                && x.NonconformanceId == Guid.Empty
                && x.Decision == QualityDecisions.Accept
                && x.TargetStatus == StockStatuses.Available
                && x.ReversedAt == null)
            .OrderByDescending(x => x.DecidedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.QUALITY_INSPECTION_NOT_RELEASED,
                "The inspection has no active release to reverse.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });

        var item = await items.Get(inspection.ItemId, cancellationToken);
        var availability = await stockAvailability.Get(
            new StockAvailabilityQuery(
                inspection.LegalEntityId,
                inspection.ItemId,
                LotId: inspection.LotId),
            cancellationToken);
        var lines = Allocate(
            availability,
            release.Quantity,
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
                null,
                StockStatuses.Available),
            cancellationToken);

        var reversedRelease = release with { ReversedAt = now };
        database.Entry(release).CurrentValues.SetValues(reversedRelease);

        var reversal = new Disposition
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = inspection.LegalEntityId,
            NonconformanceId = Guid.Empty,
            InspectionId = inspection.Id,
            Decision = QualityDecisions.ReverseRelease,
            TargetStatus = QualityStockTransitions.QualityHold,
            Quantity = release.Quantity,
            Uom = release.Uom,
            DecidedByUserId = actorUserId,
            DecidedAt = now,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
            InventoryDispositionId = movement.StockDispositionId,
            InventoryPostingId = movement.PostingId,
        };

        database.Dispositions.Add(reversal);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                    quantity = release.Quantity,
                    uom = release.Uom,
                    restoredStatus = QualityStockTransitions.QualityHold,
                    reversedBy = actorUserId,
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
                new { releaseDispositionId = release.Id, quantity = release.Quantity, uom = release.Uom },
                new
                {
                    reversalDispositionId = reversal.Id,
                    restoredStatus = QualityStockTransitions.QualityHold,
                    inventoryDispositionId = movement.StockDispositionId,
                    inventoryPostingId = movement.PostingId,
                }),
            cancellationToken);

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
                     .ThenBy(x => x.LotId?.ToString("N") ?? "")
                     .ThenBy(x => x.SerialId?.ToString("N") ?? ""))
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
                row.SerialId));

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
                    ["requested"] = quantity.ToString("0.000000"),
                    ["unallocated"] = remaining.ToString("0.000000"),
                });
        }

        return lines;
    }

    private static async Task<decimal> ConvertAsync(
        IUomConverter? converter,
        Guid itemId,
        decimal value,
        string fromUom,
        string toUom,
        CancellationToken cancellationToken)
    {
        if (string.Equals(fromUom, toUom, StringComparison.OrdinalIgnoreCase))
        {
            return Math.Round(value, 6, MidpointRounding.AwayFromZero);
        }

        if (converter is null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                $"The quantity is expressed in {fromUom} but {toUom} is required.",
                new Dictionary<string, string> { ["quantity.uom"] = toUom });
        }

        var converted = await converter.Convert(value, fromUom, toUom, itemId, cancellationToken);
        return Math.Round(converted, 6, MidpointRounding.AwayFromZero);
    }
}
