using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Quality;

internal static class QualityDispositions
{
    internal static DispositionView View(Disposition disposition) => new(
        disposition.Id,
        disposition.NonconformanceId,
        disposition.InspectionId,
        disposition.Decision,
        QualityFormat.Quantity(disposition.Quantity, disposition.Uom),
        disposition.TargetStatus,
        disposition.DecidedByUserId,
        disposition.DecidedAt,
        []);
}

internal static class DispositionEndpoints
{
    internal static async Task<IResult> Create(
        Guid nonconformanceId,
        CreateDispositionRequest body,
        QualityDbContext database,
        IStockAvailabilityReader stockAvailability,
        IStockStatusApplier stockStatusApplier,
        IItemCatalog items,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Inspect);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>());
        var idempotencyKey = QualityRequest.IdempotencyKey(request);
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
                    "QUALITY_DISPOSITION_REJECTED",
                    "The idempotency key is bound to another nonconformance.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Reused for another nonconformance." });
            }

            var current = await NonconformanceViews.FindAsync(database, tenantId, nonconformanceId, cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No nonconformance matches the identifier.");

            context.Response.Headers.ETag = $"\"{current.Version}\"";
            return Results.Ok(QualityDispositions.View(replay));
        }

        var decision = (body.Decision ?? "").Trim().ToLowerInvariant();

        if (!QualityDecisions.All.Contains(decision, StringComparer.Ordinal))
        {
            throw new Rejection(
                "QUALITY_DISPOSITION_INVALID",
                "A disposition is accept, reject, rework, return_to_supplier, or scrap.",
                new Dictionary<string, string> { ["decision"] = decision });
        }

        var targetStatus = QualityStockTransitions.EnsureTarget(body.AppliesToStockStatus);
        var expectedTarget = QualityStockTransitions.TargetFor(decision);

        if (!string.Equals(targetStatus, expectedTarget, StringComparison.Ordinal))
        {
            throw new Rejection(
                "QUALITY_DISPOSITION_TRANSITION_INVALID",
                $"The decision {decision} applies to {expectedTarget}, not {targetStatus}.",
                new Dictionary<string, string> { ["appliesToStockStatus"] = expectedTarget });
        }

        var (quantity, uom) = QualityFormat.ParsePositiveQuantity(body.Quantity, "quantity");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var nonconformance = await NonconformanceViews.LockAsync(database, tenantId, nonconformanceId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No nonconformance matches the identifier.");

        QualityRequest.RequireVersion(request, nonconformance.Version);

        var inspectionId = body.InspectionId ?? nonconformance.InspectionId;

        if (inspectionId is not { } resolvedInspectionId)
        {
            throw new Rejection(
                "QUALITY_DISPOSITION_REFERENCE_REQUIRED",
                "A disposition requires an inspection reference.",
                new Dictionary<string, string> { ["inspectionId"] = "Required." });
        }

        if (nonconformance.InspectionId is { } pinnedInspection && pinnedInspection != resolvedInspectionId)
        {
            throw new Rejection(
                "QUALITY_DISPOSITION_REJECTED",
                "The disposition inspection does not match the nonconformance inspection.",
                new Dictionary<string, string> { ["inspectionId"] = pinnedInspection.ToString() });
        }

        var inspection = await InspectionViews.FindAsync(database, tenantId, resolvedInspectionId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection matches the identifier.");

        if (inspection.ItemId != nonconformance.ItemId
            || inspection.LegalEntityId != nonconformance.LegalEntityId)
        {
            throw new Rejection(
                "QUALITY_DISPOSITION_REJECTED",
                "The inspection belongs to another item or legal entity.",
                new Dictionary<string, string> { ["inspectionId"] = inspection.Id.ToString() });
        }

        var item = await items.Get(nonconformance.ItemId, cancellationToken);
        var converter = services.GetService<IUomConverter>();
        var baseQuantity = await ConvertAsync(converter, item.ItemId, quantity, uom, item.BaseUom, cancellationToken);
        var deduction = await ConvertAsync(converter, item.ItemId, baseQuantity, item.BaseUom, nonconformance.Uom, cancellationToken);

        if (deduction > nonconformance.RemainingQuantity)
        {
            throw new Rejection(
                "QUALITY_DISPOSITION_EXCEEDS_QUANTITY",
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
                "QUALITY_DISPOSITION_REJECTED",
                "A closed nonconformance cannot receive another disposition.",
                new Dictionary<string, string> { ["status"] = nonconformance.Status });
        }

        var availability = await stockAvailability.Get(
            new StockAvailabilityQuery(
                nonconformance.LegalEntityId,
                nonconformance.ItemId,
                LotId: nonconformance.LotId),
            cancellationToken);

        var lines = Allocate(availability, baseQuantity, item.BaseUom, targetStatus, nonconformance);
        var deterministicKey = QualityRequest.DeterministicKey(tenantId, nonconformance.Id, idempotencyKey);

        await stockStatusApplier.ApplyDisposition(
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

        await QualityAudit.AppendAsync(
            services,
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

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(QualityDispositions.View(disposition));
    }

    private static List<DispositionLine> Allocate(
        IReadOnlyList<StockAvailability> availability,
        decimal quantity,
        string baseUom,
        string targetStatus,
        Nonconformance nonconformance)
    {
        var lines = new List<DispositionLine>();
        var remaining = quantity;

        if (availability.Any(x => x.SerialId is not null && x.QualityHeld > 0)
            && quantity != decimal.Truncate(quantity))
        {
            throw new Rejection(
                "QUALITY_QUANTITY_INVALID",
                "A disposition of serial-tracked stock requires a whole quantity.",
                new Dictionary<string, string> { ["quantity"] = "Whole number." });
        }

        foreach (var row in availability
                     .Where(x => x.QualityHeld > 0)
                     .OrderBy(x => x.WarehouseId)
                     .ThenBy(x => x.StorageLocationId)
                     .ThenBy(x => x.LotId?.ToString("N") ?? "")
                     .ThenBy(x => x.SerialId?.ToString("N") ?? ""))
        {
            if (remaining <= 0)
            {
                break;
            }

            var take = Math.Min(row.QualityHeld, remaining);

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
                "QUALITY_DISPOSITION_REJECTED",
                "The requested quantity exceeds the quality-held stock.",
                new Dictionary<string, string>
                {
                    ["itemId"] = nonconformance.ItemId.ToString(),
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
                "QUALITY_QUANTITY_INVALID",
                $"The quantity is expressed in {fromUom} but {toUom} is required.",
                new Dictionary<string, string> { ["quantity.uom"] = toUom });
        }

        var converted = await converter.Convert(value, fromUom, toUom, itemId, cancellationToken);
        return Math.Round(converted, 6, MidpointRounding.AwayFromZero);
    }
}
