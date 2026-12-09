using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Quality;

internal static class InspectionViews
{
    internal static Task<Inspection?> FindAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid inspectionId,
        CancellationToken cancellationToken) =>
        database.Inspections
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == inspectionId, cancellationToken);

    internal static async Task<Inspection?> LockAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid inspectionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.inspections
            WHERE tenant_id = {tenantId} AND id = {inspectionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Inspections
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == inspectionId, cancellationToken);
    }

    internal static Task<List<InspectionResult>> ResultsAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> inspectionIds,
        CancellationToken cancellationToken) =>
        inspectionIds.Count == 0
            ? Task.FromResult(new List<InspectionResult>())
            : database.InspectionResults
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && inspectionIds.Contains(x.InspectionId))
                .OrderBy(x => x.RecordedAt)
                .ToListAsync(cancellationToken);

    internal static InspectionView View(Inspection inspection, IReadOnlyList<InspectionResult> results) => new(
        inspection.Id,
        inspection.InspectionNumber,
        inspection.InspectionPlanId,
        inspection.PlanRevisionId,
        inspection.SourceType,
        inspection.SourceEventId,
        inspection.SourceDocumentId,
        inspection.LegalEntityId,
        inspection.ItemId,
        inspection.LotId,
        inspection.Quantity is { } quantity ? QualityFormat.Quantity(quantity, inspection.Uom) : null,
        inspection.Status,
        inspection.InspectorId,
        inspection.CompletedAt,
        results
            .Where(x => x.InspectionId == inspection.Id)
            .Select(x => new InspectionResultView(
                x.Id,
                x.CharacteristicCode,
                x.MeasuredValue is { } value ? QualityFormat.Plain(value) : null,
                x.Uom,
                x.Observation,
                x.Passed,
                x.RecordedAt))
            .ToList(),
        inspection.Version);
}

internal static class InspectionEndpoints
{
    internal static async Task<IResult> Create(
        CreateInspectionRequest body,
        QualityDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Inspect);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>());
        var now = DateTimeOffset.UtcNow;

        QualityFormat.EnsureIdentifier(body.ItemId, "itemId");
        QualityFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var sourceType = QualitySourceTypes.EnsureKnown(body.SourceType, "QUALITY_SOURCE_INVALID");
        var sourceEventId = QualityFormat.Text(
            body.SourceEventId,
            "sourceEventId",
            128,
            true,
            "PLATFORM_SETTING_VALUE_INVALID");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        var item = await items.Get(body.ItemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                "QUALITY_ITEM_INACTIVE",
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        await items.GetCompanySettings(body.ItemId, body.LegalEntityId, cancellationToken);

        var duplicate = await database.Inspections
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.SourceType == sourceType
                    && x.SourceEventId == sourceEventId,
                cancellationToken);

        if (duplicate)
        {
            throw new Rejection(
                "QUALITY_DUPLICATE_INSPECTION",
                "An inspection already exists for this source event.",
                new Dictionary<string, string> { ["sourceEventId"] = sourceEventId });
        }

        var (quantity, uom) = QualityFormat.ParseOptionalQuantity(body.Quantity, item.BaseUom, "quantity");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var plan = await ResolvePlanAsync(database, tenantId, body, sourceType, cancellationToken);

        var revision = await QualityPlans.FindRevisionAsync(
            database,
            tenantId,
            plan.Id,
            plan.CurrentRevisionId,
            cancellationToken)
            ?? throw new Rejection(
                "QUALITY_PLAN_NOT_ACTIVE",
                "The inspection plan has no active revision.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });

        var characteristics = await database.InspectionCharacteristics
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ToListAsync(cancellationToken);

        if (characteristics.Count == 0)
        {
            throw new Rejection(
                "QUALITY_PLAN_CHARACTERISTIC_REQUIRED",
                "The pinned inspection plan revision has no characteristics.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        var inspectionNumber = (await numbering.Allocate(
            new DocumentNumberRequest(QualityNumbers.Module, QualityNumbers.Inspection, body.LegalEntityId),
            cancellationToken)).Value;

        var inspection = new Inspection
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            ItemId = body.ItemId,
            InspectionNumber = inspectionNumber,
            InspectionPlanId = plan.Id,
            PlanRevisionId = revision.Id,
            SourceType = sourceType,
            SourceEventId = sourceEventId,
            SourceDocumentId = body.SourceDocumentId,
            LotId = body.LotId,
            Quantity = quantity,
            Uom = uom,
            Status = QualityStatuses.InspectionPending,
            InspectorId = null,
            OpenedAt = now,
            CompletedAt = null,
            Version = 1,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
        };

        database.Inspections.Add(inspection);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "InspectionOpened",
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
                    inspection.InspectionPlanId,
                    inspection.PlanRevisionId,
                    inspection.Status,
                    inspection.Quantity,
                    inspection.Uom,
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (QualityErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "QUALITY_DUPLICATE_INSPECTION",
                "An inspection already exists for this source event or document.",
                new Dictionary<string, string> { ["sourceEventId"] = sourceEventId });
        }

        await QualityAudit.AppendAsync(
            services,
            new AuditEntry(
                "opened",
                "Inspection",
                inspection.Id,
                inspection.LegalEntityId,
                null,
                new
                {
                    inspection.InspectionNumber,
                    inspection.SourceType,
                    inspection.SourceEventId,
                    inspection.InspectionPlanId,
                    inspection.PlanRevisionId,
                }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{inspection.Version}\"";
        return Results.Created(
            $"/api/v1/inspections/{inspection.Id}",
            InspectionViews.View(inspection, []));
    }

    internal static async Task<IResult> List(
        QualityDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? lotId,
        Guid? sourceDocumentId,
        DateOnly? fromDate,
        DateOnly? toDate,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = QualityRequest.Limit(request);
        var cursor = QualityRequest.Cursor(request);
        var (from, to) = Range(fromDate, toDate);

        var query = database.Inspections
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (lotId is { } lot)
        {
            query = query.Where(x => x.LotId == lot);
        }

        if (sourceDocumentId is { } document)
        {
            query = query.Where(x => x.SourceDocumentId == document);
        }

        if (from is { } start)
        {
            var startAt = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.OpenedAt >= startAt);
        }

        if (to is { } end)
        {
            var endAt = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.OpenedAt < endAt);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await QualityPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var results = await InspectionViews.ResultsAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? QualityRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<InspectionView>(
            rows.Select(x => InspectionViews.View(x, results)).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid inspectionId,
        QualityDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var inspection = await InspectionViews.FindAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection matches the identifier.");

        var results = await InspectionViews.ResultsAsync(database, tenantId, [inspection.Id], cancellationToken);

        context.Response.Headers.ETag = $"\"{inspection.Version}\"";
        return Results.Ok(InspectionViews.View(inspection, results));
    }

    internal static async Task<IResult> RecordResult(
        Guid inspectionId,
        CreateInspectionResultRequest body,
        QualityDbContext database,
        IDocumentNumbering numbering,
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
        var now = DateTimeOffset.UtcNow;

        var characteristicCode = QualityFormat.Text(
            body.CharacteristicCode,
            "characteristicCode",
            32,
            true,
            "PLATFORM_SETTING_VALUE_INVALID").ToUpperInvariant();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var inspection = await InspectionViews.LockAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection matches the identifier.");

        QualityRequest.RequireVersion(request, inspection.Version);

        if (inspection.Status is QualityStatuses.InspectionPassed or QualityStatuses.InspectionFailed)
        {
            throw new Rejection(
                "QUALITY_INSPECTION_CLOSED",
                "A completed inspection cannot receive further results.",
                new Dictionary<string, string> { ["status"] = inspection.Status });
        }

        var revision = await QualityPlans.FindRevisionAsync(
            database,
            tenantId,
            inspection.InspectionPlanId,
            inspection.PlanRevisionId,
            cancellationToken)
            ?? throw new Rejection(
                "QUALITY_PLAN_NOT_ACTIVE",
                "The pinned inspection plan revision no longer exists.",
                new Dictionary<string, string> { ["planRevisionId"] = inspection.PlanRevisionId.ToString() });

        var characteristics = await database.InspectionCharacteristics
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ToListAsync(cancellationToken);

        var characteristic = characteristics.FirstOrDefault(
            x => string.Equals(x.Code, characteristicCode, StringComparison.OrdinalIgnoreCase))
            ?? throw new Rejection(
                "QUALITY_CHARACTERISTIC_NOT_FOUND",
                "No characteristic of the pinned revision carries this code.",
                new Dictionary<string, string> { ["characteristicCode"] = characteristicCode });

        var existing = await database.InspectionResults
            .Where(x => x.TenantId == tenantId && x.InspectionId == inspection.Id)
            .ToListAsync(cancellationToken);

        if (existing.Any(x => x.CharacteristicId == characteristic.Id))
        {
            throw new Rejection(
                "QUALITY_RESULT_ALREADY_RECORDED",
                "A result already exists for this characteristic.",
                new Dictionary<string, string> { ["characteristicCode"] = characteristicCode });
        }

        var (measuredValue, uom, observation, failed) = ValidateMeasurement(body, characteristic);

        var result = new InspectionResult
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            InspectionId = inspection.Id,
            CharacteristicId = characteristic.Id,
            CharacteristicCode = characteristic.Code,
            MeasuredValue = measuredValue,
            Uom = uom,
            Observation = observation,
            Passed = !failed,
            RecordedAt = now,
            RecordedByUserId = actorUserId,
        };

        var priorStatus = inspection.Status;
        var priorVersion = inspection.Version;

        database.InspectionResults.Add(result);

        var completed = existing.Count + 1 == characteristics.Count;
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
        var failureNonconformance = failed
            ? await OpenFailureNonconformanceAsync(
                database,
                numbering,
                inspection,
                characteristic,
                tenantId,
                actorUserId,
                correlationId,
                now,
                cancellationToken)
            : null;

        if (failureNonconformance is not null)
        {
            var nonconformanceEvent = Guid.NewGuid();

            Outbox.Add(
                database,
                Outbox.Create(
                    tenantId,
                    nonconformanceEvent,
                    "NonconformanceOpened",
                    new
                    {
                        eventId = nonconformanceEvent,
                        tenantId,
                        occurredAt = now,
                        nonconformanceId = failureNonconformance.Id,
                        failureNonconformance.NonconformanceNumber,
                        failureNonconformance.InspectionId,
                        failureNonconformance.LotId,
                        failureNonconformance.ItemId,
                        failureNonconformance.LegalEntityId,
                        failureNonconformance.QuantityAffected,
                        failureNonconformance.Uom,
                        failureNonconformance.ReasonCode,
                        failureNonconformance.DetectedAt,
                        failureNonconformance.Status,
                    },
                    now,
                    correlationId));
        }

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                completed
                    ? anyFailed
                        ? "InspectionFailed"
                        : "InspectionCompleted"
                    : "InspectionResultRecorded",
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
                    status,
                    characteristicCode = characteristic.Code,
                    measuredValue,
                    uom,
                    observation,
                    passed = !failed,
                    inspectorId = actorUserId,
                    nonconformanceId = failureNonconformance?.Id,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await QualityAudit.AppendAsync(
            services,
            new AuditEntry(
                completed ? anyFailed ? "failed" : "passed" : "result-recorded",
                "Inspection",
                inspection.Id,
                inspection.LegalEntityId,
                new { status = priorStatus, version = priorVersion },
                new { status, characteristicCode, passed = !failed }),
            cancellationToken);

        if (failureNonconformance is not null)
        {
            await QualityAudit.AppendAsync(
                services,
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
                        failureNonconformance.QuantityAffected,
                        failureNonconformance.ReasonCode,
                    }),
                cancellationToken);
        }

        context.Response.Headers.ETag = $"\"{updated.Version}\"";

        return Results.Ok(InspectionViews.View(updated, [ ..existing, result ]));
    }

    private static async Task<InspectionPlan> ResolvePlanAsync(
        QualityDbContext database,
        Guid tenantId,
        CreateInspectionRequest body,
        string sourceType,
        CancellationToken cancellationToken)
    {
        var candidate = body.InspectionPlanId is { } planId
            ? await database.InspectionPlans
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == planId, cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection plan matches the identifier.")
            : await QualityPlans.FindActiveAsync(
                database,
                tenantId,
                body.ItemId,
                sourceType,
                body.LegalEntityId,
                cancellationToken)
                ?? throw new Rejection(
                    "QUALITY_PLAN_NOT_ACTIVE",
                    "No active inspection plan covers this item, source type, and legal entity.",
                    new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });

        var plan = await QualityPlans.LockAsync(database, tenantId, candidate.Id, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection plan matches the identifier.");

        if (plan.Status != QualityStatuses.PlanActive
            || plan.ItemId != body.ItemId
            || plan.LegalEntityId != body.LegalEntityId
            || plan.SourceType != sourceType)
        {
            throw new Rejection(
                "QUALITY_PLAN_CONFLICT",
                "The inspection plan does not cover this item, source type, and legal entity.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        return plan;
    }

    private static async Task<Nonconformance?> OpenFailureNonconformanceAsync(
        QualityDbContext database,
        IDocumentNumbering numbering,
        Inspection inspection,
        InspectionCharacteristic characteristic,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var exists = await database.Nonconformances
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.InspectionId == inspection.Id
                    && x.CharacteristicId == characteristic.Id,
                cancellationToken);

        if (exists)
        {
            return null;
        }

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
            NonconformanceNumber = number,
            QuantityAffected = quantity,
            RemainingQuantity = quantity,
            Uom = inspection.Uom,
            ReasonCode = "CHARACTERISTIC_FAILED",
            Status = QualityStatuses.NonconformanceOpen,
            DetectedAt = now,
            CreatedAt = now,
            ClosedAt = null,
            Version = 1,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
        };

        database.Nonconformances.Add(nonconformance);
        return nonconformance;
    }

    private static (decimal? MeasuredValue, string Uom, string? Observation, bool Failed) ValidateMeasurement(
        CreateInspectionResultRequest body,
        InspectionCharacteristic characteristic)
    {
        var observation = (body.Observation ?? "").Trim();

        if (observation.Length > 512)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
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
                "QUALITY_MEASUREMENT_INVALID",
                $"The characteristic {characteristic.Code} is measured in {characteristic.Uom}.",
                new Dictionary<string, string> { ["uom"] = characteristic.Uom });
        }

        if (string.IsNullOrWhiteSpace(body.MeasuredValue))
        {
            if (observation.Length == 0)
            {
                throw new Rejection(
                    "QUALITY_RESULT_VALUE_REQUIRED",
                    "A result requires a measured value or an explicit observation.",
                    new Dictionary<string, string> { ["measuredValue"] = "A value or an observation is required." });
            }

            return (null, characteristic.Uom, observation, !body.Passed);
        }

        var raw = body.MeasuredValue.Trim();

        if (!decimal.TryParse(raw, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            throw new Rejection(
                "QUALITY_MEASUREMENT_INVALID",
                "The measured value must be a decimal number.",
                new Dictionary<string, string> { ["measuredValue"] = "Decimal number." });
        }

        if (QualityMeasurement.DecimalPlaces(raw) > characteristic.Precision)
        {
            throw new Rejection(
                "QUALITY_MEASUREMENT_INVALID",
                $"The measured value carries more than {characteristic.Precision} decimal places.",
                new Dictionary<string, string>
                {
                    ["measuredValue"] = $"At most {characteristic.Precision} decimal places.",
                });
        }

        var rounded = Math.Round(value, characteristic.Precision, MidpointRounding.AwayFromZero);
        var withinLimits = QualityMeasurement.Passes(rounded, characteristic.LowerLimit, characteristic.UpperLimit);

        return (rounded, characteristic.Uom, observation.Length == 0 ? null : observation, !withinLimits || !body.Passed);
    }

    private static (DateOnly? From, DateOnly? To) Range(DateOnly? fromDate, DateOnly? toDate)
    {
        if (fromDate is { } start && toDate is { } end && start > end)
        {
            throw new Rejection(
                "QUALITY_HISTORY_RANGE_INVALID",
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
