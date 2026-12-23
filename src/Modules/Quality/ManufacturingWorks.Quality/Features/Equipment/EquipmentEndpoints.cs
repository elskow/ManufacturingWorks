using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static class EquipmentEndpoints
{
    internal static async Task<IResult> List(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? status,
        bool? overdueOnly,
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
        var now = DateTimeOffset.UtcNow;
        var query = database.MeasurementEquipment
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

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = EquipmentStatuses.Ensure(status, "status");
            query = query.Where(x => x.Status == normalized);
        }

        if (overdueOnly == true)
        {
            query = query.Where(x =>
                x.Status != EquipmentStatuses.Retired
                && x.NextCalibrationDueAt != null
                && x.NextCalibrationDueAt < now);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<MeasurementEquipmentView>(
            rows.Select(row => EquipmentViews.View(row, now)).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid equipmentId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var equipment = await database.MeasurementEquipment
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == equipmentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No measuring equipment matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.Read, equipment.LegalEntityId, cancellationToken);
        context.SetVersionHeader(equipment.Version);
        return Results.Ok(EquipmentViews.View(equipment, DateTimeOffset.UtcNow));
    }

    internal static async Task<IResult> Create(
        CreateMeasurementEquipmentRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.Demand(QualityPermissions.EquipmentManage, body.LegalEntityId, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        var code = EquipmentRules.NormalizeCode(body.Code);
        var name = Format.Text(body.Name, "name", 256, true);
        var serialNumber = EquipmentRules.NullIfEmpty(
            Format.Text(body.SerialNumber, "serialNumber", 128, false));
        var location = EquipmentRules.NullIfEmpty(
            Format.Text(body.Location, "location", 256, false));
        var interval = EquipmentRules.EnsureInterval(body.CalibrationIntervalDays, "calibrationIntervalDays");
        var status = body.Status is null
            ? EquipmentStatuses.Active
            : EquipmentStatuses.Ensure(body.Status, "status");

        var exists = await database.MeasurementEquipment
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == body.LegalEntityId
                    && x.Code == code,
                cancellationToken);

        if (exists)
        {
            throw CodeConflict(code);
        }

        var equipment = new MeasurementEquipment
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            Code = code,
            Name = name,
            SerialNumber = serialNumber,
            Location = location,
            Status = status,
            CalibrationIntervalDays = interval,
            LastCalibratedAt = null,
            NextCalibrationDueAt = null,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.MeasurementEquipment.Add(equipment);
        AddStatusEvent(
            database,
            tenantId,
            equipment,
            previousStatus: null,
            equipment.Status,
            "created",
            actorUserId,
            null,
            now,
            correlationId);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw CodeConflict(code);
        }

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "MeasurementEquipment",
                equipment.Id,
                equipment.LegalEntityId,
                null,
                new
                {
                    equipment.Code,
                    equipment.Name,
                    equipment.SerialNumber,
                    equipment.Location,
                    equipment.Status,
                    equipment.CalibrationIntervalDays,
                }),
            cancellationToken);

        context.SetVersionHeader(equipment.Version);
        return Results.Created(
            $"/api/v1/quality/equipment/{equipment.Id}",
            EquipmentViews.View(equipment, now));
    }

    internal static async Task<IResult> Update(
        Guid equipmentId,
        UpdateMeasurementEquipmentRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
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
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.measurement_equipment
            WHERE tenant_id = {tenantId} AND id = {equipmentId}
            FOR UPDATE
            """,
            cancellationToken);

        var equipment = await database.MeasurementEquipment
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == equipmentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No measuring equipment matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.EquipmentManage, equipment.LegalEntityId, cancellationToken);
        request.RequireVersion(equipment.Version);

        var name = body.Name is null ? equipment.Name : Format.Text(body.Name, "name", 256, true);
        var location = body.Location is null
            ? equipment.Location
            : EquipmentRules.NullIfEmpty(Format.Text(body.Location, "location", 256, false));
        var interval = body.CalibrationIntervalDays is { } suppliedInterval
            ? EquipmentRules.EnsureInterval(suppliedInterval, "calibrationIntervalDays")
            : equipment.CalibrationIntervalDays;
        var status = body.Status is null
            ? equipment.Status
            : EquipmentStatuses.Ensure(body.Status, "status");

        if (name == equipment.Name
            && location == equipment.Location
            && interval == equipment.CalibrationIntervalDays
            && status == equipment.Status)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(equipment.Version);
            return Results.Ok(EquipmentViews.View(equipment, now));
        }

        var priorName = equipment.Name;
        var priorLocation = equipment.Location;
        var priorInterval = equipment.CalibrationIntervalDays;
        var priorStatus = equipment.Status;
        var priorVersion = equipment.Version;
        var updated = equipment with
        {
            Name = name,
            Location = location,
            CalibrationIntervalDays = interval,
            Status = status,
            Version = priorVersion + 1,
            UpdatedAt = now,
        };

        database.Entry(equipment).CurrentValues.SetValues(updated);

        if (status != priorStatus)
        {
            AddStatusEvent(
                database,
                tenantId,
                updated,
                priorStatus,
                status,
                "updated",
                actorUserId,
                null,
                now,
                correlationId);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "MeasurementEquipment",
                equipment.Id,
                equipment.LegalEntityId,
                new
                {
                    Name = priorName,
                    Location = priorLocation,
                    CalibrationIntervalDays = priorInterval,
                    Status = priorStatus,
                    Version = priorVersion,
                },
                new
                {
                    updated.Name,
                    updated.Location,
                    updated.CalibrationIntervalDays,
                    updated.Status,
                    updated.Version,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(EquipmentViews.View(updated, now));
    }

    internal static async Task<IResult> RecordCalibration(
        Guid equipmentId,
        RecordCalibrationRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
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
        var result = CalibrationResults.Ensure(body.Result);
        var certificateReference = EquipmentRules.NullIfEmpty(
            Format.Text(body.CertificateReference, "certificateReference", 128, false));
        var notes = EquipmentRules.NullIfEmpty(
            Format.Text(body.Notes, "notes", 1024, false));
        var performedAt = now;

        if (body.PerformedAt is { } suppliedPerformedAt)
        {
            if (suppliedPerformedAt == default)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "performedAt must be a valid timestamp.",
                    new Dictionary<string, string> { ["performedAt"] = "Required ISO-8601 timestamp." });
            }

            performedAt = suppliedPerformedAt.ToUniversalTime();
        }

        DateTimeOffset? explicitNextDue = null;

        if (body.NextDueAt is { } suppliedNextDue)
        {
            if (suppliedNextDue == default || suppliedNextDue.ToUniversalTime() <= performedAt)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "nextDueAt must be after performedAt.",
                    new Dictionary<string, string> { ["nextDueAt"] = "A timestamp after performedAt." });
            }

            explicitNextDue = suppliedNextDue.ToUniversalTime();
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.measurement_equipment
            WHERE tenant_id = {tenantId} AND id = {equipmentId}
            FOR UPDATE
            """,
            cancellationToken);

        var equipment = await database.MeasurementEquipment
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == equipmentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No measuring equipment matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.EquipmentManage, equipment.LegalEntityId, cancellationToken);
        request.RequireVersion(equipment.Version);

        if (equipment.Status == EquipmentStatuses.Retired)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_EQUIPMENT_RETIRED,
                "A retired measuring equipment cannot be calibrated.",
                new Dictionary<string, string> { ["status"] = equipment.Status });
        }

        if (body.ReturnToService == true)
        {
            await scopeAuthorizer.Demand(QualityPermissions.PlanManage, equipment.LegalEntityId, cancellationToken);
        }

        DateTimeOffset? effectiveNextDue;
        DateTimeOffset? lastCalibratedAt = equipment.LastCalibratedAt;
        DateTimeOffset? nextCalibrationDueAt = equipment.NextCalibrationDueAt;
        var status = equipment.Status;

        if (result is CalibrationResults.Passed or CalibrationResults.Adjusted)
        {
            effectiveNextDue = explicitNextDue ?? performedAt.AddDays(equipment.CalibrationIntervalDays);
            lastCalibratedAt = performedAt;
            nextCalibrationDueAt = effectiveNextDue;

            if (equipment.Status is EquipmentStatuses.OutOfService or EquipmentStatuses.InCalibration)
            {
                status = EquipmentStatuses.Active;
            }
        }
        else
        {
            effectiveNextDue = explicitNextDue;
            status = body.ReturnToService == true
                ? EquipmentStatuses.Active
                : EquipmentStatuses.OutOfService;
        }

        var priorStatus = equipment.Status;
        var priorLastCalibratedAt = equipment.LastCalibratedAt;
        var priorNextCalibrationDueAt = equipment.NextCalibrationDueAt;
        var priorVersion = equipment.Version;
        var updated = equipment with
        {
            Status = status,
            LastCalibratedAt = lastCalibratedAt,
            NextCalibrationDueAt = nextCalibrationDueAt,
            Version = priorVersion + 1,
            UpdatedAt = now,
        };

        database.Entry(equipment).CurrentValues.SetValues(updated);

        var record = new CalibrationRecord
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            EquipmentId = equipment.Id,
            PerformedAt = performedAt,
            PerformedBy = actorUserId,
            Result = result,
            CertificateReference = certificateReference,
            Notes = notes,
            NextDueAt = effectiveNextDue,
            Version = 1,
            CreatedAt = now,
        };

        database.CalibrationRecords.Add(record);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CalibrationRecorded",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    calibrationRecordId = record.Id,
                    equipmentId = equipment.Id,
                    equipment.Code,
                    equipment.LegalEntityId,
                    performedAt,
                    performedBy = actorUserId,
                    result,
                    certificateReference,
                    notes,
                    nextDueAt = effectiveNextDue,
                    lastCalibratedAt,
                    nextCalibrationDueAt,
                    equipmentStatus = status,
                    equipmentVersion = updated.Version,
                },
                now,
                correlationId));

        if (status != priorStatus)
        {
            AddStatusEvent(
                database,
                tenantId,
                updated,
                priorStatus,
                status,
                result == CalibrationResults.Failed
                    ? body.ReturnToService == true
                        ? "calibration_failed_returned_to_service"
                        : "calibration_failed"
                    : "calibration_passed",
                actorUserId,
                record.Id,
                now,
                correlationId);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "recorded",
                "CalibrationRecord",
                record.Id,
                equipment.LegalEntityId,
                null,
                new
                {
                    record.EquipmentId,
                    record.PerformedAt,
                    record.PerformedBy,
                    record.Result,
                    record.CertificateReference,
                    record.Notes,
                    record.NextDueAt,
                }),
            cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "calibration-recorded",
                "MeasurementEquipment",
                equipment.Id,
                equipment.LegalEntityId,
                new
                {
                    Status = priorStatus,
                    LastCalibratedAt = priorLastCalibratedAt,
                    NextCalibrationDueAt = priorNextCalibrationDueAt,
                    Version = priorVersion,
                },
                new
                {
                    updated.Status,
                    updated.LastCalibratedAt,
                    updated.NextCalibrationDueAt,
                    updated.Version,
                    calibrationRecordId = record.Id,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Created(
            $"/api/v1/quality/equipment/{equipment.Id}/calibrations/{record.Id}",
            EquipmentViews.RecordView(record));
    }

    internal static async Task<IResult> ListCalibrations(
        Guid equipmentId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var equipment = await database.MeasurementEquipment
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == equipmentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No measuring equipment matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.Read, equipment.LegalEntityId, cancellationToken);

        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.CalibrationRecords
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.EquipmentId == equipmentId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<CalibrationRecordView>(
            rows.Select(EquipmentViews.RecordView).ToList(),
            page));
    }

    private static void AddStatusEvent(
        QualityDbContext database,
        Guid tenantId,
        MeasurementEquipment equipment,
        string? previousStatus,
        string status,
        string reason,
        Guid actorUserId,
        Guid? calibrationRecordId,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "EquipmentStatusChanged",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    equipmentId = equipment.Id,
                    equipment.Code,
                    equipment.LegalEntityId,
                    previousStatus,
                    status,
                    reason,
                    calibrationRecordId,
                    nextCalibrationDueAt = equipment.NextCalibrationDueAt,
                    changedBy = actorUserId,
                },
                now,
                correlationId));
    }

    private static Rejection CodeConflict(string code) =>
        new(
            RejectionCodes.PLATFORM_CODE_CONFLICT,
            "Measuring equipment with this code already exists for the legal entity.",
            new Dictionary<string, string> { ["code"] = code });
}
