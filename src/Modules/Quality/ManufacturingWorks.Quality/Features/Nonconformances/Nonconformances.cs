using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static class NonconformanceViews
{
    internal static Task<Nonconformance?> FindAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid nonconformanceId,
        CancellationToken cancellationToken) =>
        database.Nonconformances
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == nonconformanceId, cancellationToken);

    internal static async Task<Nonconformance?> LockAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid nonconformanceId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.nonconformances
            WHERE tenant_id = {tenantId} AND id = {nonconformanceId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Nonconformances
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == nonconformanceId, cancellationToken);
    }

    internal static Task<List<Disposition>> DispositionsAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> nonconformanceIds,
        CancellationToken cancellationToken) =>
        nonconformanceIds.Count == 0
            ? Task.FromResult(new List<Disposition>())
            : database.Dispositions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && nonconformanceIds.Contains(x.NonconformanceId))
                .OrderBy(x => x.DecidedAt)
                .ToListAsync(cancellationToken);

    internal static NonconformanceView View(Nonconformance nonconformance, IReadOnlyList<Disposition> dispositions) => new(
        nonconformance.Id,
        nonconformance.NonconformanceNumber,
        nonconformance.ItemId,
        nonconformance.LegalEntityId,
        nonconformance.InspectionId,
        nonconformance.LotId,
        nonconformance.CharacteristicId,
        nonconformance.SampleNumber,
        Format.Quantity(nonconformance.QuantityAffected, nonconformance.Uom),
        Format.Quantity(nonconformance.RemainingQuantity, nonconformance.Uom),
        nonconformance.ReasonCode,
        string.IsNullOrWhiteSpace(nonconformance.Severity) ? QualityNonconformanceSeverities.Major : nonconformance.Severity,
        string.IsNullOrWhiteSpace(nonconformance.SourceType) ? QualityNonconformanceSourceTypes.Other : nonconformance.SourceType,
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
        nonconformance.ClosedAt,
        nonconformance.CorrectionReasonCode,
        nonconformance.SuccessorNonconformanceId,
        nonconformance.VoidReason,
        nonconformance.VoidedAt,
        nonconformance.VoidedAt is not null || nonconformance.VoidReason is not null,
        dispositions
            .Where(x => x.NonconformanceId == nonconformance.Id)
            .Select(QualityDispositions.View)
            .ToList(),
        nonconformance.Version);
}

internal static partial class NonconformanceEndpoints
{
    internal static async Task<IResult> Create(
        CreateNonconformanceRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IStockAvailabilityReader stockAvailability,
        IPurchaseOrderReferenceReader purchaseOrders,
        IBusinessPartnerDirectory businessPartners,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.Demand(QualityPermissions.NonconformanceRecord, body.LegalEntityId, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.ItemId, "itemId");
        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        var item = await items.Get(tenantId, body.ItemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        await items.GetCompanySettings(tenantId, body.ItemId, body.LegalEntityId, cancellationToken);

        if (body.InspectionId is null && body.LotId is null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_NONCONFORMANCE_SOURCE_REQUIRED,
                "A nonconformance requires at least one inspection or lot reference.",
                new Dictionary<string, string>
                {
                    ["inspectionId"] = "An inspection or lot reference is required.",
                    ["lotId"] = "An inspection or lot reference is required.",
                });
        }

        var effectiveLotId = body.LotId;
        Inspection? linkedInspection = null;

        if (body.InspectionId is { } inspectionId)
        {
            linkedInspection = await InspectionViews.FindAsync(database, tenantId, inspectionId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

            if (linkedInspection.ItemId != body.ItemId || linkedInspection.LegalEntityId != body.LegalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_NONCONFORMANCE_SOURCE_REQUIRED,
                    "The inspection belongs to another item or legal entity.",
                    new Dictionary<string, string> { ["inspectionId"] = inspectionId.ToString() });
            }

            if (body.LotId is { } providedLot
                && linkedInspection.LotId is { } inspectionLot
                && providedLot != inspectionLot)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_SOURCE_INVALID,
                    "The nonconformance lot does not match the inspection lot.",
                    new Dictionary<string, string>
                    {
                        ["lotId"] = providedLot.ToString(),
                        ["inspectionLotId"] = inspectionLot.ToString(),
                    });
            }

            effectiveLotId ??= linkedInspection.LotId;
        }

        var supplierAttribution = await NonconformanceSupplierAttributionRules.ResolveCreateAsync(
            tenantId,
            body.LegalEntityId,
            body.SupplierId,
            body.PurchaseOrderId,
            linkedInspection,
            purchaseOrders,
            businessPartners,
            cancellationToken);

        Guid? characteristicId = null;

        if (body.CharacteristicId is { } suppliedCharacteristic && suppliedCharacteristic != Guid.Empty)
        {
            if (linkedInspection is null)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_NONCONFORMANCE_SOURCE_REQUIRED,
                    "A characteristic reference requires an inspection.",
                    new Dictionary<string, string> { ["characteristicId"] = "Requires inspectionId." });
            }

            var characteristicExists = await database.InspectionCharacteristics
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.RevisionId == linkedInspection.PlanRevisionId
                        && x.Id == suppliedCharacteristic,
                    cancellationToken);

            if (!characteristicExists)
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_SOURCE_INVALID,
                    "The characteristic does not belong to the inspection plan revision.",
                    new Dictionary<string, string>
                    {
                        ["characteristicId"] = suppliedCharacteristic.ToString(),
                        ["inspectionId"] = linkedInspection.Id.ToString(),
                    });
            }

            characteristicId = suppliedCharacteristic;
        }

        if (effectiveLotId is { } effectiveLot)
        {
            await QualityLots.EnsureOwnedAsync(
                stockAvailability,
                body.LegalEntityId,
                body.ItemId,
                effectiveLot,
                "lotId",
                cancellationToken);
        }

        var (quantity, uom) = QualityFormat.ParsePositiveQuantity(body.QuantityAffected, "quantityAffected");
        var reasonCode = QualityReasonCodes.NormalizeCode(body.ReasonCode, "reasonCode");
        var severity = QualityNonconformanceSeverities.Ensure(body.Severity);
        var sourceType = QualityNonconformanceSourceTypes.Ensure(body.SourceType);
        var ownerId = body.OwnerId is { } owner && owner != Guid.Empty ? owner : (Guid?)null;
        var dueDate = body.DueDate is { } due && due != default ? due : (DateOnly?)null;
        var containmentText = Format.Text(body.Containment, "containment", 1024, false);
        var containment = containmentText.Length == 0 ? null : containmentText;
        await QualityReasonCodes.EnsureSeededAsync(database, tenantId, cancellationToken);
        await QualityReasonCodes.RequireActiveAsync(database, tenantId, reasonCode, cancellationToken);

        if (body.DetectedAt is not { } suppliedDetectedAt || suppliedDetectedAt == default)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DETECTED_AT_INVALID,
                "A valid detected-at timestamp is required.",
                new Dictionary<string, string> { ["detectedAt"] = "Required ISO-8601 timestamp." });
        }

        var detectedAt = suppliedDetectedAt.ToUniversalTime();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var number = (await numbering.Allocate(
            new DocumentNumberRequest(QualityNumbers.Module, QualityNumbers.Nonconformance, body.LegalEntityId),
            cancellationToken)).Value;

        var nonconformance = new Nonconformance
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            ItemId = body.ItemId,
            InspectionId = body.InspectionId,
            LotId = effectiveLotId,
            CharacteristicId = characteristicId,
            NonconformanceNumber = number,
            QuantityAffected = quantity,
            RemainingQuantity = quantity,
            Uom = uom,
            ReasonCode = reasonCode,
            Severity = severity,
            SourceType = sourceType,
            SupplierId = supplierAttribution.SupplierId,
            PurchaseOrderId = supplierAttribution.PurchaseOrderId,
            PurchaseOrderNumber = supplierAttribution.PurchaseOrderNumber,
            SupplierCode = supplierAttribution.SupplierCode,
            SupplierName = supplierAttribution.SupplierName,
            OwnerId = ownerId,
            DueDate = dueDate,
            Containment = containment,
            Status = QualityStatuses.NonconformanceOpen,
            DetectedAt = detectedAt,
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

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "NonconformanceRecorded",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    nonconformanceId = nonconformance.Id,
                    nonconformance.NonconformanceNumber,
                    nonconformance.InspectionId,
                    nonconformance.LotId,
                    nonconformance.CharacteristicId,
                    nonconformance.ItemId,
                    nonconformance.LegalEntityId,
                    nonconformance.QuantityAffected,
                    nonconformance.RemainingQuantity,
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

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "recorded",
                "Nonconformance",
                nonconformance.Id,
                nonconformance.LegalEntityId,
                null,
                new
                {
                    nonconformance.NonconformanceNumber,
                    nonconformance.ItemId,
                    nonconformance.InspectionId,
                    nonconformance.LotId,
                    nonconformance.CharacteristicId,
                    nonconformance.QuantityAffected,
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
                }),
            cancellationToken);

        context.SetVersionHeader(nonconformance.Version);
        return Results.Created(
            $"/api/v1/nonconformances/{nonconformance.Id}",
            NonconformanceViews.View(nonconformance, []));
    }

    internal static async Task<IResult> List(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? lotId,
        string? status,
        string? severity,
        string? sourceType,
        Guid? ownerId,
        Guid? supplierId,
        Guid? purchaseOrderId,
        DateOnly? fromDate,
        DateOnly? toDate,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        if (legalEntityId is { } scopedLegalEntity)
        {
            await scopeAuthorizer.Demand(QualityPermissions.Read, scopedLegalEntity, cancellationToken);
        }
        else
        {
            session.Demand(QualityPermissions.Read);
        }
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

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

        var query = database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateIds = await query.Select(x => x.LegalEntityId).Distinct().ToListAsync(cancellationToken);
            var allowedIds = (await scopeAuthorizer.AllowedLegalEntityIds(
                QualityPermissions.Read,
                candidateIds,
                cancellationToken)).ToHashSet();
            query = query.Where(x => allowedIds.Contains(x.LegalEntityId));
        }

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (lotId is { } lot)
        {
            query = query.Where(x => x.LotId == lot);
        }

        if (!string.IsNullOrWhiteSpace(severity))
        {
            var normalized = QualityNonconformanceSeverities.Ensure(severity);
            query = query.Where(x => x.Severity == normalized);
        }

        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            var normalized = QualityNonconformanceSourceTypes.Ensure(sourceType);
            query = query.Where(x => x.SourceType == normalized);
        }

        if (ownerId is { } owner)
        {
            query = query.Where(x => x.OwnerId == owner);
        }

        if (supplierId is { } supplier)
        {
            query = query.Where(x => x.SupplierId == supplier);
        }

        if (purchaseOrderId is { } purchaseOrder)
        {
            query = query.Where(x => x.PurchaseOrderId == purchaseOrder);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();

            if (normalized is not (QualityStatuses.NonconformanceOpen or QualityStatuses.NonconformanceClosed))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status must be open or closed.",
                    new Dictionary<string, string> { ["status"] = "open or closed." });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (fromDate is { } from)
        {
            var startAt = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.DetectedAt >= startAt);
        }

        if (toDate is { } to)
        {
            var endAt = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.DetectedAt < endAt);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var dispositions = await NonconformanceViews.DispositionsAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<NonconformanceView>(
            rows.Select(x => NonconformanceViews.View(x, dispositions)).ToList(),
            page));
    }
}
