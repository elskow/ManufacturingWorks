using System.Globalization;
using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static class WorkCentersEndpoints
{
    internal static async Task<IResult> Create(
        CreateWorkCenterRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IFacilityDirectory facilities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty || body.FacilityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity and a facility are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["facilityId"] = "Required."
                });
        }

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, body.LegalEntityId, cancellationToken);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureActive(entity);

        var facility = await facilities.Find(body.FacilityId, cancellationToken);

        if (facility is null || facility.LegalEntityId != body.LegalEntityId || !facility.IsActive)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The facility must be active and belong to the legal entity.",
                new Dictionary<string, string> { ["facilityId"] = "An active facility of the legal entity." });
        }

        var code = Format.Text(body.Code, "code", 32, true).ToUpperInvariant();
        var name = Format.Text(body.Name, "name", 128, true);

        var exists = await database.WorkCenters
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == body.LegalEntityId && x.Code == code,
                cancellationToken);

        if (exists)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_WORK_CENTER_CODE_DUPLICATE,
                $"Work-center code {code} is already in use for the legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var workCenter = new WorkCenter
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            LegalEntityId = body.LegalEntityId,
            FacilityId = body.FacilityId,
            Code = code,
            Name = name,
            Status = DefinitionStatuses.Active,
            CreatedAt = now,
            UpdatedAt = now
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.WorkCenters.Add(workCenter);
        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "WorkCenterCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    workCenterId = workCenter.Id,
                    workCenter.Code,
                    workCenter.Name,
                    workCenter.LegalEntityId,
                    workCenter.FacilityId,
                    workCenter.Status,
                    workCenter.Version
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry("created", "WorkCenter", workCenter.Id, workCenter.LegalEntityId, null, new
            {
                workCenter.Code,
                workCenter.FacilityId
            }),
            cancellationToken);

        context.SetVersionHeader(workCenter.Version);
        return Results.Created(
            $"/api/v1/work-centers/{workCenter.Id}",
            WorkCenterQueries.View(workCenter, []));
    }

    internal static async Task<IResult> List(
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? facilityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var explicitEntity = legalEntityId is { } scopeEntityId && scopeEntityId != Guid.Empty;
        if (explicitEntity)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.Read, legalEntityId!.Value, cancellationToken);
        }
        else
        {
            session.Demand(ManufacturingPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.WorkCenters
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (explicitEntity)
        {
            query = query.Where(x => x.LegalEntityId == legalEntityId!.Value);
        }
        else
        {
            var candidates = await query.Select(x => x.LegalEntityId).Distinct().ToListAsync(cancellationToken);
            var allowedEntities = await scopeAuthorizer.AllowedLegalEntityIds(
                ManufacturingPermissions.Read,
                candidates,
                cancellationToken);
            query = query.Where(x => allowedEntities.Contains(x.LegalEntityId));
        }

        if (facilityId is { } facility)
        {
            query = query.Where(x => x.FacilityId == facility);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var rates = await WorkCenterQueries.RatesAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var byWorkCenter = rates
            .GroupBy(x => x.WorkCenterId)
            .ToDictionary(x => x.Key, x => x.ToList());

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<WorkCenterView>(
            rows.Select(x => WorkCenterQueries.View(x, byWorkCenter.GetValueOrDefault(x.Id, []))).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid workCenterId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var workCenter = await WorkCenterQueries.FindAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.Read, workCenter.LegalEntityId, cancellationToken);

        if (legalEntityId is { } requestedEntity
            && requestedEntity != Guid.Empty
            && requestedEntity != workCenter.LegalEntityId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the legal entity.");
        }

        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);

        context.SetVersionHeader(workCenter.Version);
        return Results.Ok(WorkCenterQueries.View(workCenter, rates));
    }

    internal static async Task<IResult> AddRate(
        Guid workCenterId,
        CreateWorkCenterRateRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var labor = ManufacturingFormat.ParseMoney(body.LaborRatePerHour, "laborRatePerHour");
        var machine = ManufacturingFormat.ParseMoney(body.MachineRatePerHour, "machineRatePerHour");

        if (!string.Equals(labor.Currency, machine.Currency, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                "The labor and machine rates must share one currency.",
                new Dictionary<string, string> { ["machineRatePerHour.currency"] = labor.Currency });
        }

        var overhead = ManufacturingFormat.ParsePercentage(body.OverheadPercentage, "overheadPercentage", 0m, 100m);
        var effectiveFrom = Format.EnsureDate(body.EffectiveFrom, "effectiveFrom");
        var effectiveTo = body.EffectiveTo;

        if (effectiveTo is { } end && end < effectiveFrom)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "effectiveTo may not precede effectiveFrom.",
                new Dictionary<string, string> { ["effectiveTo"] = "On or after effectiveFrom." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var workCenter = await WorkCenterQueries.LockAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, workCenter.LegalEntityId, cancellationToken);

        request.RequireVersion(workCenter.Version);

        var entity = await legalEntities.Get(workCenter.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureCurrency(labor.Currency, entity.BaseCurrency, "laborRatePerHour.currency");

        var existing = await database.WorkCenterRates
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id)
            .ToListAsync(cancellationToken);

        var overlaps = existing.Any(rate =>
            effectiveFrom <= (rate.EffectiveTo ?? DateOnly.MaxValue)
            && (effectiveTo ?? DateOnly.MaxValue) >= rate.EffectiveFrom);

        if (overlaps)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RATE_PERIOD_CONFLICT,
                "An effective rate already covers part of the requested period.",
                new Dictionary<string, string> { ["effectiveFrom"] = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        var created = new WorkCenterRate
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            WorkCenterId = workCenter.Id,
            LaborRatePerHour = labor.Amount,
            MachineRatePerHour = machine.Amount,
            OverheadPercentage = overhead,
            Currency = entity.BaseCurrency,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo,
            CreatedAt = now
        };

        database.WorkCenterRates.Add(created);

        var updated = workCenter with
        {
            Version = workCenter.Version + 1,
            UpdatedAt = now
        };

        database.Entry(workCenter).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "WorkCenterRateCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    workCenterId = workCenter.Id,
                    rateId = created.Id,
                    created.LaborRatePerHour,
                    created.MachineRatePerHour,
                    created.OverheadPercentage,
                    created.Currency,
                    created.EffectiveFrom,
                    created.EffectiveTo,
                    workCenterVersion = updated.Version
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "rate_added",
                "WorkCenter",
                workCenter.Id,
                workCenter.LegalEntityId,
                null,
                new { created.LaborRatePerHour, created.MachineRatePerHour, created.OverheadPercentage, created.EffectiveFrom }),
            cancellationToken);

        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(WorkCenterQueries.View(updated, rates));
    }

    internal static async Task<IResult> Update(
        Guid workCenterId,
        UpdateWorkCenterRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IFacilityDirectory facilities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var workCenter = await WorkCenterQueries.LockAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, workCenter.LegalEntityId, cancellationToken);
        request.RequireVersion(workCenter.Version);

        var code = body.Code is null
            ? workCenter.Code
            : Format.Text(body.Code, "code", 32, true).ToUpperInvariant();
        var name = body.Name is null
            ? workCenter.Name
            : Format.Text(body.Name, "name", 128, true);
        var facilityId = workCenter.FacilityId;

        if (body.FacilityId is { } requestedFacilityId)
        {
            if (requestedFacilityId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "The facility must be active and belong to the legal entity.",
                    new Dictionary<string, string> { ["facilityId"] = "Required." });
            }

            var facility = await facilities.Find(requestedFacilityId, cancellationToken);

            if (facility is null || facility.LegalEntityId != workCenter.LegalEntityId || !facility.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "The facility must be active and belong to the legal entity.",
                    new Dictionary<string, string> { ["facilityId"] = "An active facility of the legal entity." });
            }

            facilityId = requestedFacilityId;
        }

        if (code != workCenter.Code)
        {
            var duplicate = await database.WorkCenters
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.LegalEntityId == workCenter.LegalEntityId
                        && x.Id != workCenter.Id
                        && x.Code == code,
                    cancellationToken);

            if (duplicate)
            {
                throw new Rejection(
                    RejectionCodes.MANUFACTURING_WORK_CENTER_CODE_DUPLICATE,
                    $"Work-center code {code} is already in use for the legal entity.",
                    new Dictionary<string, string> { ["code"] = code });
            }
        }

        var updated = workCenter with
        {
            Code = code,
            Name = name,
            FacilityId = facilityId,
            Version = workCenter.Version + 1,
            UpdatedAt = now
        };

        database.Entry(workCenter).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "WorkCenterUpdated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    workCenterId = workCenter.Id,
                    updated.Code,
                    updated.Name,
                    updated.LegalEntityId,
                    updated.FacilityId,
                    previousCode = workCenter.Code,
                    previousName = workCenter.Name,
                    previousFacilityId = workCenter.FacilityId,
                    version = updated.Version
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_WORK_CENTER_CODE_DUPLICATE,
                $"Work-center code {code} is already in use for the legal entity.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "WorkCenter",
                workCenter.Id,
                workCenter.LegalEntityId,
                new { workCenter.Code, workCenter.Name, workCenter.FacilityId, workCenter.Version },
                new { updated.Code, updated.Name, updated.FacilityId, updated.Version }),
            cancellationToken);

        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);
        context.SetVersionHeader(updated.Version);
        return Results.Ok(WorkCenterQueries.View(updated, rates));
    }

    internal static async Task<IResult> Delete(
        Guid workCenterId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var workCenter = await WorkCenterQueries.LockAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, workCenter.LegalEntityId, cancellationToken);
        request.RequireVersion(workCenter.Version);

        var referenced = await database.RoutingOperations
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id, cancellationToken)
            || await database.ProductionOrderOperations
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id, cancellationToken)
            || await database.ProductionReports
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id, cancellationToken);

        if (referenced)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_WORK_CENTER_IN_USE,
                "The work center is referenced by routing operations, production operations, or reports.",
                new Dictionary<string, string> { ["workCenterId"] = workCenter.Id.ToString() });
        }

        await database.WorkCenterCalendarDays
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id)
            .ExecuteDeleteAsync(cancellationToken);
        await database.WorkCenterCalendarExceptions
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id)
            .ExecuteDeleteAsync(cancellationToken);
        await database.WorkCenterRates
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id)
            .ExecuteDeleteAsync(cancellationToken);
        database.WorkCenters.Remove(workCenter);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "WorkCenterDeleted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    workCenterId = workCenter.Id,
                    workCenter.Code,
                    workCenter.LegalEntityId,
                    workCenter.FacilityId,
                    previousVersion = workCenter.Version
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "deleted",
                "WorkCenter",
                workCenter.Id,
                workCenter.LegalEntityId,
                new { workCenter.Code, workCenter.Name, workCenter.FacilityId, workCenter.Version },
                null),
            cancellationToken);

        context.SetVersionHeader(workCenter.Version + 1);
        return Results.NoContent();
    }

    internal static async Task<IResult> Deactivate(
        Guid workCenterId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var workCenter = await WorkCenterQueries.LockAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, workCenter.LegalEntityId, cancellationToken);
        request.RequireVersion(workCenter.Version);

        if (string.Equals(workCenter.Status, DefinitionStatuses.Inactive, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            var existingRates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);
            context.SetVersionHeader(workCenter.Version);
            return Results.Ok(WorkCenterQueries.View(workCenter, existingRates));
        }

        var hasPendingOperations = await (
            from operation in database.ProductionOrderOperations.AsNoTracking()
            join order in database.ProductionOrders.AsNoTracking() on operation.ProductionOrderId equals order.Id
            where operation.TenantId == tenantId
                && order.TenantId == tenantId
                && operation.WorkCenterId == workCenter.Id
                && (order.Status == ProductionOrderStatuses.Released
                    || order.Status == ProductionOrderStatuses.InProgress
                    || order.Status == ProductionOrderStatuses.OnHold)
                && operation.Status != OperationStatuses.Completed
            select operation.Id).AnyAsync(cancellationToken);

        if (hasPendingOperations)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_WORK_CENTER_IN_USE,
                "Active production orders have pending operations at the work center.",
                new Dictionary<string, string> { ["workCenterId"] = workCenter.Id.ToString() });
        }

        var updated = workCenter with
        {
            Status = DefinitionStatuses.Inactive,
            Version = workCenter.Version + 1,
            UpdatedAt = now
        };

        database.Entry(workCenter).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "WorkCenterDeactivated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    workCenterId = workCenter.Id,
                    workCenter.Code,
                    workCenter.LegalEntityId,
                    workCenter.FacilityId,
                    previousStatus = workCenter.Status,
                    status = updated.Status,
                    version = updated.Version
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "deactivated",
                "WorkCenter",
                workCenter.Id,
                workCenter.LegalEntityId,
                new { status = workCenter.Status, workCenter.Version },
                new { status = updated.Status, updated.Version }),
            cancellationToken);

        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);
        context.SetVersionHeader(updated.Version);
        return Results.Ok(WorkCenterQueries.View(updated, rates));
    }

    internal static async Task<IResult> Reactivate(
        Guid workCenterId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var workCenter = await WorkCenterQueries.LockAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, workCenter.LegalEntityId, cancellationToken);
        request.RequireVersion(workCenter.Version);

        if (string.Equals(workCenter.Status, DefinitionStatuses.Active, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            var existingRates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);
            context.SetVersionHeader(workCenter.Version);
            return Results.Ok(WorkCenterQueries.View(workCenter, existingRates));
        }

        var updated = workCenter with
        {
            Status = DefinitionStatuses.Active,
            Version = workCenter.Version + 1,
            UpdatedAt = now
        };

        database.Entry(workCenter).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "WorkCenterReactivated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    workCenterId = workCenter.Id,
                    workCenter.Code,
                    workCenter.LegalEntityId,
                    workCenter.FacilityId,
                    previousStatus = workCenter.Status,
                    status = updated.Status,
                    version = updated.Version
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "reactivated",
                "WorkCenter",
                workCenter.Id,
                workCenter.LegalEntityId,
                new { status = workCenter.Status, workCenter.Version },
                new { status = updated.Status, updated.Version }),
            cancellationToken);

        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);
        context.SetVersionHeader(updated.Version);
        return Results.Ok(WorkCenterQueries.View(updated, rates));
    }

    internal static async Task<IResult> UpdateRate(
        Guid workCenterId,
        Guid rateId,
        CreateWorkCenterRateRequest body,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var labor = ManufacturingFormat.ParseMoney(body.LaborRatePerHour, "laborRatePerHour");
        var machine = ManufacturingFormat.ParseMoney(body.MachineRatePerHour, "machineRatePerHour");

        if (!string.Equals(labor.Currency, machine.Currency, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                "The labor and machine rates must share one currency.",
                new Dictionary<string, string> { ["machineRatePerHour.currency"] = labor.Currency });
        }

        var overhead = ManufacturingFormat.ParsePercentage(body.OverheadPercentage, "overheadPercentage", 0m, 100m);
        var effectiveFrom = Format.EnsureDate(body.EffectiveFrom, "effectiveFrom");
        var effectiveTo = body.EffectiveTo;

        if (effectiveTo is { } end && end < effectiveFrom)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "effectiveTo may not precede effectiveFrom.",
                new Dictionary<string, string> { ["effectiveTo"] = "On or after effectiveFrom." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var workCenter = await WorkCenterQueries.LockAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, workCenter.LegalEntityId, cancellationToken);
        request.RequireVersion(workCenter.Version);

        var rate = await database.WorkCenterRates
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id && x.Id == rateId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work-center rate matches the identifier.");

        var entity = await legalEntities.Get(workCenter.LegalEntityId, cancellationToken);
        ManufacturingFormat.EnsureCurrency(labor.Currency, entity.BaseCurrency, "laborRatePerHour.currency");

        var existing = await database.WorkCenterRates
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id && x.Id != rate.Id)
            .ToListAsync(cancellationToken);

        var overlaps = existing.Any(other =>
            effectiveFrom <= (other.EffectiveTo ?? DateOnly.MaxValue)
            && (effectiveTo ?? DateOnly.MaxValue) >= other.EffectiveFrom);

        if (overlaps)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_RATE_PERIOD_CONFLICT,
                "An effective rate already covers part of the requested period.",
                new Dictionary<string, string> { ["effectiveFrom"] = effectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }

        var previous = rate;
        var updatedRate = rate with
        {
            LaborRatePerHour = labor.Amount,
            MachineRatePerHour = machine.Amount,
            OverheadPercentage = overhead,
            Currency = entity.BaseCurrency,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo
        };

        database.Entry(rate).CurrentValues.SetValues(updatedRate);

        var updatedCenter = workCenter with
        {
            Version = workCenter.Version + 1,
            UpdatedAt = now
        };

        database.Entry(workCenter).CurrentValues.SetValues(updatedCenter);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "WorkCenterRateUpdated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    workCenterId = workCenter.Id,
                    rateId = rate.Id,
                    updatedRate.LaborRatePerHour,
                    updatedRate.MachineRatePerHour,
                    updatedRate.OverheadPercentage,
                    updatedRate.Currency,
                    updatedRate.EffectiveFrom,
                    updatedRate.EffectiveTo,
                    previousEffectiveFrom = previous.EffectiveFrom,
                    previousEffectiveTo = previous.EffectiveTo,
                    workCenterVersion = updatedCenter.Version
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "rate_updated",
                "WorkCenter",
                workCenter.Id,
                workCenter.LegalEntityId,
                new { previous.LaborRatePerHour, previous.MachineRatePerHour, previous.OverheadPercentage, previous.EffectiveFrom, previous.EffectiveTo },
                new { updatedRate.LaborRatePerHour, updatedRate.MachineRatePerHour, updatedRate.OverheadPercentage, updatedRate.EffectiveFrom, updatedRate.EffectiveTo }),
            cancellationToken);

        var rates = await WorkCenterQueries.RatesAsync(database, tenantId, [workCenter.Id], cancellationToken);
        context.SetVersionHeader(updatedCenter.Version);
        return Results.Ok(WorkCenterQueries.View(updatedCenter, rates));
    }

    internal static async Task<IResult> DeleteRate(
        Guid workCenterId,
        Guid rateId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var workCenter = await WorkCenterQueries.LockAsync(database, tenantId, workCenterId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work center matches the identifier.");

        await scopeAuthorizer.Demand(ManufacturingPermissions.RoutingManage, workCenter.LegalEntityId, cancellationToken);
        request.RequireVersion(workCenter.Version);

        var rate = await database.WorkCenterRates
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.WorkCenterId == workCenter.Id && x.Id == rateId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No work-center rate matches the identifier.");

        database.WorkCenterRates.Remove(rate);

        var updatedCenter = workCenter with
        {
            Version = workCenter.Version + 1,
            UpdatedAt = now
        };

        database.Entry(workCenter).CurrentValues.SetValues(updatedCenter);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "WorkCenterRateRemoved",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    workCenterId = workCenter.Id,
                    rateId = rate.Id,
                    rate.LaborRatePerHour,
                    rate.MachineRatePerHour,
                    rate.OverheadPercentage,
                    rate.EffectiveFrom,
                    rate.EffectiveTo,
                    workCenterVersion = updatedCenter.Version
                },
                now,
                ManufacturingRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "rate_removed",
                "WorkCenter",
                workCenter.Id,
                workCenter.LegalEntityId,
                new { rate.Id, rate.LaborRatePerHour, rate.MachineRatePerHour, rate.OverheadPercentage, rate.EffectiveFrom, rate.EffectiveTo },
                null),
            cancellationToken);

        context.SetVersionHeader(updatedCenter.Version);
        return Results.NoContent();
    }
}
