using System.Globalization;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class CreateLegalEntity
{
    internal sealed record Request(
        Guid OrganizationId,
        string? Code,
        string? Name,
        string? CountryCode,
        string? TimeZone,
        string? BaseCurrency,
        string? TaxRegistrationNumber = null,
        bool? IsVatRegistered = null,
        string? TaxOfficeCode = null,
        string? RegisteredAddress = null);

    internal static async Task<IResult> Handle(
        Request request,
        PlatformDbContext database,
        IPermissionEvaluator evaluator,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureManage);
        var tenantId = session.RequiredTenantId;
        var decision = await evaluator.Evaluate(
            new PermissionRequest(TenancySupport.StructureManage, ScopeType.Tenant, tenantId),
            cancellationToken);

        if (!decision.Permitted)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                "Creating a legal entity requires structure management at the tenant scope.");
        }

        var organizationExists = await database.Organizations
            .AnyAsync(x => x.TenantId == tenantId && x.Id == request.OrganizationId, cancellationToken);

        if (!organizationExists)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_HIERARCHY_INVALID,
                "The organization does not belong to this tenant.",
                new Dictionary<string, string> { ["organizationId"] = request.OrganizationId.ToString() });
        }

        var code = TenancySupport.Code(request.Code);
        var name = TenancySupport.Name(request.Name);
        var countryCode = TenancySupport.CountryCode(request.CountryCode);
        var timeZone = TenancySupport.TimeZone(request.TimeZone);
        var baseCurrency = TenancySupport.Currency(request.BaseCurrency);
        var taxRegistrationNumber = TenancySupport.TaxRegistrationNumber(request.TaxRegistrationNumber, countryCode);
        var isVatRegistered = request.IsVatRegistered ?? false;
        var taxOfficeCode = TenancySupport.TaxOfficeCode(request.TaxOfficeCode);
        var registeredAddress = TenancySupport.RegisteredAddress(request.RegisteredAddress);

        if (await database.LegalEntities.AnyAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_CONFLICT,
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var legalEntity = new LegalEntity
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OrganizationId = request.OrganizationId,
            Version = 1,
            Code = code,
            Name = name,
            CountryCode = countryCode,
            BaseCurrency = baseCurrency,
            TimeZone = timeZone,
            TaxRegistrationNumber = taxRegistrationNumber,
            IsVatRegistered = isVatRegistered,
            TaxOfficeCode = taxOfficeCode,
            RegisteredAddress = registeredAddress,
            Status = PlatformStatuses.Active,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var series = DocumentSeriesProvisioning
            .BuildSeries(tenantId, legalEntity.Id, DocumentSeriesProvisioning.Year(legalEntity.TimeZone, DateTimeOffset.UtcNow))
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.LegalEntities.Add(legalEntity);
        database.DocumentSeries.AddRange(series);

        var provisioningEventId = Guid.NewGuid();
        PlatformOutbox.Add(database, PlatformOutbox.Create(
            tenantId,
            provisioningEventId,
            Control.ProvisioningConsumer.LegalEntityProvisioningRequested,
            new
            {
                eventId = provisioningEventId,
                tenantId,
                legalEntityId = legalEntity.Id,
                baseCurrency = legalEntity.BaseCurrency,
                timeZone = legalEntity.TimeZone,
                provisionDate = TenancySupport.ProvisionDate(legalEntity.TimeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                actorUserId = session.UserId,
                occurredAt = legalEntity.CreatedAt
            },
            legalEntity.CreatedAt,
            http.TraceIdentifier));
        TenancySupport.AddStructureEvent(database, http, tenantId, "legal_entity", legalEntity.Id, legalEntity.OrganizationId, "created", legalEntity.Id, legalEntity.CreatedAt);

        foreach (var documentSeries in series)
        {
            TenancySupport.AddDocumentSeriesConfiguredEvent(database, http, documentSeries);
        }

        await TenancySupport.SaveCodesAsync(database, code, "code", cancellationToken);
        await TenancySupport.AuditAsync(database, http, tenantId, legalEntity.Id, TenancySupport.Actor(principal), "legal-entity", legalEntity.Id, "created", "LegalEntity", legalEntity.Id, null, legalEntity, cancellationToken);

        foreach (var documentSeries in series)
        {
            await TenancySupport.AuditAsync(database, http, tenantId, legalEntity.Id, TenancySupport.Actor(principal), "document-series", documentSeries.Id, "created", "DocumentSeries", documentSeries.Id, null, documentSeries, cancellationToken);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created($"/api/v1/legal-entities/{legalEntity.Id}", LegalEntityView.From(legalEntity));
    }
}

internal static class ListLegalEntities
{
    internal static async Task<IResult> Handle(
        PlatformDbContext database,
        IPermissionEvaluator evaluator,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(TenancySupport.StructureRead);
        var tenantId = session.RequiredTenantId;

        var limit = request.Limit();
        var cursor = request.Cursor();

        var entityIds = await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var allowed = new List<Guid>();

        foreach (var entityId in entityIds)
        {
            var decision = await evaluator.Evaluate(
                new PermissionRequest(TenancySupport.StructureRead, ScopeType.LegalEntity, entityId),
                cancellationToken);

            if (decision.Permitted)
            {
                allowed.Add(entityId);
            }
        }

        var query = database.LegalEntities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && allowed.Contains(x.Id));

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<LegalEntityView>(items.Select(LegalEntityView.From).ToList(), page));
    }
}

internal static class GetLegalEntity
{
    internal static async Task<IResult> Handle(
        Guid legalEntityId,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var legalEntity = await database.LegalEntities
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == legalEntityId, cancellationToken);

        if (legalEntity is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No legal entity matches the identifier.");
        }

        await scopeAuthorizer.Demand(TenancySupport.StructureRead, legalEntityId, cancellationToken);
        http.SetVersionHeader(legalEntity.Version);

        return Results.Ok(LegalEntityView.From(legalEntity));
    }
}

internal static class PatchLegalEntity
{
    internal sealed record Request(
        string? Name,
        string? TimeZone,
        string? BaseCurrency,
        string? Status,
        bool? LegalHold,
        string? TaxRegistrationNumber = null,
        bool? IsVatRegistered = null,
        string? TaxOfficeCode = null,
        string? RegisteredAddress = null);

    internal static async Task<IResult> Handle(
        Guid legalEntityId,
        Request request,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IPostedJournalReader postedJournals,
        IEnumerable<IOpenScopeTransactionReader> openScopeReaders,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var legalEntity = await database.LegalEntities
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == legalEntityId, cancellationToken);

        if (legalEntity is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No legal entity matches the identifier.");
        }

        await scopeAuthorizer.Demand(TenancySupport.StructureManage, legalEntityId, cancellationToken);
        var version = http.Request.RequireVersion(legalEntity.Version);
        var name = request.Name is null ? legalEntity.Name : TenancySupport.Name(request.Name);
        var timeZone = request.TimeZone is null ? legalEntity.TimeZone : TenancySupport.TimeZone(request.TimeZone);
        var baseCurrency = request.BaseCurrency is null ? legalEntity.BaseCurrency : TenancySupport.Currency(request.BaseCurrency);
        var taxRegistrationNumber = request.TaxRegistrationNumber is null
            ? legalEntity.TaxRegistrationNumber
            : TenancySupport.TaxRegistrationNumber(request.TaxRegistrationNumber, legalEntity.CountryCode);
        var isVatRegistered = request.IsVatRegistered ?? legalEntity.IsVatRegistered;
        var taxOfficeCode = request.TaxOfficeCode is null
            ? legalEntity.TaxOfficeCode
            : TenancySupport.TaxOfficeCode(request.TaxOfficeCode);
        var registeredAddress = request.RegisteredAddress is null
            ? legalEntity.RegisteredAddress
            : TenancySupport.RegisteredAddress(request.RegisteredAddress);

        if (baseCurrency != legalEntity.BaseCurrency
            && await postedJournals.HasPostedJournal(tenantId, legalEntityId, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_BASE_CURRENCY_LOCKED,
                "The base currency cannot change after the legal entity has posted journal entries.",
                new Dictionary<string, string> { ["baseCurrency"] = legalEntity.BaseCurrency });
        }

        var now = DateTimeOffset.UtcNow;
        var legalHold = request.LegalHold ?? legalEntity.LegalHold;
        var status = request.Status is null ? legalEntity.Status : LegalEntityStatus(request.Status);
        var deactivatedAt = status == PlatformStatuses.Inactive
            ? legalEntity.Status == PlatformStatuses.Inactive ? legalEntity.DeactivatedAt : now
            : null;

        if (status == PlatformStatuses.Inactive && legalEntity.Status != PlatformStatuses.Inactive)
        {
            await EnsureUnusedAsync(database, tenantId, legalEntityId, cancellationToken);
            await ScopeUsage.EnsureUnusedAsync(openScopeReaders, tenantId, ScopeType.LegalEntity, legalEntityId, cancellationToken);
        }

        if (name == legalEntity.Name
            && timeZone == legalEntity.TimeZone
            && baseCurrency == legalEntity.BaseCurrency
            && taxRegistrationNumber == legalEntity.TaxRegistrationNumber
            && isVatRegistered == legalEntity.IsVatRegistered
            && taxOfficeCode == legalEntity.TaxOfficeCode
            && registeredAddress == legalEntity.RegisteredAddress
            && status == legalEntity.Status
            && legalHold == legalEntity.LegalHold
            && deactivatedAt == legalEntity.DeactivatedAt)
        {
            http.SetVersionHeader(legalEntity.Version);
            return Results.Ok(LegalEntityView.From(legalEntity));
        }

        var updated = legalEntity with
        {
            Name = name,
            TimeZone = timeZone,
            BaseCurrency = baseCurrency,
            TaxRegistrationNumber = taxRegistrationNumber,
            IsVatRegistered = isVatRegistered,
            TaxOfficeCode = taxOfficeCode,
            RegisteredAddress = registeredAddress,
            Status = status,
            LegalHold = legalHold,
            CreatedAt = legalEntity.CreatedAt,
            DeactivatedAt = deactivatedAt,
            Version = version + 1
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var changeType = status == legalEntity.Status
            ? "updated"
            : status == PlatformStatuses.Active ? "reactivated" : "deactivated";
        TenancySupport.AddStructureEvent(database, http, tenantId, "legal_entity", legalEntityId, legalEntity.OrganizationId, changeType, legalEntityId, now);
        await TenancySupport.AuditAsync(database, http, tenantId, legalEntityId, TenancySupport.Actor(principal), "legal-entity", legalEntityId, "updated", "LegalEntity", legalEntityId, legalEntity, updated, cancellationToken);
        database.Entry(legalEntity).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(LegalEntityView.From(updated));
    }

    private static string LegalEntityStatus(string status) => status.Trim().ToLowerInvariant() switch
    {
        PlatformStatuses.Active => PlatformStatuses.Active,
        PlatformStatuses.Inactive => PlatformStatuses.Inactive,
        _ => throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "status must be active or inactive.",
            new Dictionary<string, string> { ["status"] = "active or inactive." })
    };

    internal static async Task EnsureUnusedAsync(
        PlatformDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var facilityInUse = await database.Facilities
            .AnyAsync(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && x.Status != PlatformStatuses.Inactive, cancellationToken);

        var warehouseInUse = await database.Warehouses
            .AnyAsync(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && x.Status != PlatformStatuses.Inactive, cancellationToken);

        if (facilityInUse || warehouseInUse)
        {
            throw TenancySupport.StructureInUse(
                "legalEntityId",
                legalEntityId,
                "An active facility or warehouse still references the legal entity.");
        }

        var facilityIds = await database.Facilities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var warehouseIds = await database.Warehouses
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var scopedAssignments = await database.RoleAssignments
            .AsNoTracking()
            .Where(x => x.EffectiveFrom <= now
                && (x.ScopeType == "legal_entity" || x.ScopeType == "facility" || x.ScopeType == "warehouse"))
            .Select(x => new { x.MembershipId, x.ScopeType, x.ScopeId })
            .ToListAsync(cancellationToken);
        var matchingMemberships = scopedAssignments
            .Where(x => x.MembershipId is not null
                && ((x.ScopeType == "legal_entity" && x.ScopeId == legalEntityId)
                    || (x.ScopeType == "facility" && x.ScopeId is { } facilityId && facilityIds.Contains(facilityId))
                    || (x.ScopeType == "warehouse" && x.ScopeId is { } warehouseId && warehouseIds.Contains(warehouseId))))
            .Select(x => x.MembershipId!.Value)
            .Distinct()
            .ToList();

        if (matchingMemberships.Count > 0)
        {
            var activeMember = await database.Memberships
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId && x.Status == PlatformStatuses.Active && matchingMemberships.Contains(x.Id),
                    cancellationToken);

            if (activeMember)
            {
                throw TenancySupport.StructureInUse(
                    "legalEntityId",
                    legalEntityId,
                    "Active memberships still hold scoped role assignments in the legal entity.");
            }
        }
    }
}

internal static class DeactivateLegalEntity
{
    internal static async Task<IResult> Handle(
        Guid legalEntityId,
        PlatformDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IEnumerable<IOpenScopeTransactionReader> openScopeReaders,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var legalEntity = await database.LegalEntities
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == legalEntityId, cancellationToken);

        if (legalEntity is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No legal entity matches the identifier.");
        }

        await scopeAuthorizer.Demand(TenancySupport.StructureManage, legalEntityId, cancellationToken);
        var version = http.Request.RequireVersion(legalEntity.Version);

        if (legalEntity.Status == PlatformStatuses.Inactive)
        {
            http.SetVersionHeader(legalEntity.Version);
            return Results.Ok(LegalEntityView.From(legalEntity));
        }

        await PatchLegalEntity.EnsureUnusedAsync(database, tenantId, legalEntityId, cancellationToken);
        await ScopeUsage.EnsureUnusedAsync(openScopeReaders, tenantId, ScopeType.LegalEntity, legalEntityId, cancellationToken);

        var updated = legalEntity with
        {
            Status = PlatformStatuses.Inactive,
            DeactivatedAt = DateTimeOffset.UtcNow,
            Version = version + 1
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        TenancySupport.AddStructureEvent(database, http, tenantId, "legal_entity", legalEntityId, legalEntity.OrganizationId, "deactivated", legalEntityId, updated.DeactivatedAt ?? DateTimeOffset.UtcNow);
        await TenancySupport.AuditAsync(database, http, tenantId, legalEntityId, TenancySupport.Actor(principal), "legal-entity", legalEntityId, "deactivated", "LegalEntity", legalEntityId, legalEntity, updated, cancellationToken);
        database.Entry(legalEntity).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(LegalEntityView.From(updated));
    }
}
