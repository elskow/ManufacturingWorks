using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.Platform.Access;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Tenancy;

internal static partial class ProvisionTenant
{
    internal static async Task<IResult> Handle(
        Request request,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand("platform.tenant.provision");

        var requestKey = http.Request.Headers["Idempotency-Key"].ToString().Trim();

        if (requestKey.Length == 0 || requestKey.Length > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Idempotency-Key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Required, at most 200 characters." });
        }

        var legalName = TenancySupport.Name(request.LegalName, "legalName");
        var countryCode = TenancySupport.CountryCode(request.CountryCode, "countryCode");
        var timeZone = TenancySupport.TimeZone(request.TimeZone, "timeZone");
        var baseCurrency = TenancySupport.Currency(request.BaseCurrency, "baseCurrency");

        var existing = await database.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.ProvisioningRequestKey == requestKey, cancellationToken);

        var actorUserId = TenancySupport.Actor(principal)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING,
                "Tenant provisioning requires an authenticated operator.");

        if (existing is not null)
        {
            var replayed = await ReplayAsync(database, existing, legalName, countryCode, timeZone, baseCurrency, cancellationToken);
            var replayLegalEntityId = await FirstLegalEntityIdAsync(database, existing.Id, cancellationToken);
            EnqueueTenantProvisioningRequested(database, http, existing, replayLegalEntityId, actorUserId);
            await database.SaveChangesAsync(cancellationToken);

            return replayed;
        }

        var now = DateTimeOffset.UtcNow;
        var tenantId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var legalEntityId = Guid.NewGuid();
        var facilityId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var storageLocationId = Guid.NewGuid();

        var tenant = new Tenant
        {
            Id = tenantId,
            Version = 1,
            LegalName = legalName,
            CountryCode = countryCode,
            TimeZone = timeZone,
            BaseCurrency = baseCurrency,
            Status = PlatformStatuses.Active,
            ProvisionedAt = now,
            ProvisioningRequestKey = requestKey,
        };

        var organization = new Organization
        {
            Id = organizationId,
            TenantId = tenantId,
            Version = 1,
            Code = "HQ",
            Name = legalName,
            Status = PlatformStatuses.Active,
            CreatedAt = now,
        };

        var legalEntity = new LegalEntity
        {
            Id = legalEntityId,
            TenantId = tenantId,
            OrganizationId = organizationId,
            Version = 1,
            Code = "LE1",
            Name = legalName,
            CountryCode = countryCode,
            BaseCurrency = baseCurrency,
            TimeZone = timeZone,
            Status = PlatformStatuses.Active,
            CreatedAt = now,
        };

        var facility = new Facility
        {
            Id = facilityId,
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            Version = 1,
            Code = "MAIN",
            Name = "Main Facility",
            AddressLine1 = legalName,
            AddressLine2 = null,
            City = "Headquarters",
            PostalCode = null,
            CountryCode = countryCode,
            Status = PlatformStatuses.Active,
            CreatedAt = now,
        };

        var warehouse = new Warehouse
        {
            Id = warehouseId,
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            FacilityId = facilityId,
            Version = 1,
            Code = "MAIN",
            Name = "Main Warehouse",
            Status = PlatformStatuses.Active,
            CreatedAt = now,
        };

        var storageLocation = new StorageLocation
        {
            Id = storageLocationId,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            Version = 1,
            Code = $"{warehouse.Code}-DEFAULT",
            Name = "Default",
            IsDefault = true,
            Status = PlatformStatuses.Active,
            CreatedAt = now,
        };

        var membership = new Membership
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserId = actorUserId,
            Status = PlatformStatuses.Active,
            CreatedAt = now,
        };

        var assignment = new RoleAssignment
        {
            Id = Guid.NewGuid(),
            MembershipId = membership.Id,
            UserId = actorUserId,
            RoleCode = "tenant-admin",
            ScopeType = "tenant",
            ScopeId = null,
            EffectiveFrom = now,
            CreatedAt = now,
        };

        var series = DocumentSeriesProvisioning.BuildSeries(tenantId, legalEntityId, DocumentSeriesProvisioning.Year(timeZone, now)).ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            database.Tenants.Add(tenant);
            database.Organizations.Add(organization);
            database.LegalEntities.Add(legalEntity);
            database.Facilities.Add(facility);
            database.Warehouses.Add(warehouse);
            database.StorageLocations.Add(storageLocation);
            database.Memberships.Add(membership);
            database.RoleAssignments.Add(assignment);
            AccessSupport.AddRoleAssignmentChangedEvent(database, http, tenantId, actorUserId, assignment.RoleCode, assignment.ScopeType, assignment.ScopeId, "created", assignment.EffectiveFrom);

            database.TenantSettings.Add(new TenantSettings
            {
                TenantId = tenantId,
                Version = 1,
                MfaPolicy = "optional",
                DefaultTimeZone = timeZone,
                AccessTokenMinutes = 15,
                RefreshTokenHours = 8,
                IdleTimeoutMinutes = 30,
                AttachmentMimeAllowlist = ["application/pdf", "image/png", "image/jpeg"],
            });
            database.DocumentSeries.AddRange(series);

            var tenantProvisionedEventId = Guid.NewGuid();
            PlatformOutbox.Add(database, PlatformOutbox.Create(
                tenantId,
                tenantProvisionedEventId,
                "TenantProvisioned",
                new
                {
                    eventId = tenantProvisionedEventId,
                    tenantId,
                    organizationId,
                    legalEntityId,
                    defaultWarehouseId = warehouseId,
                    baseCurrency,
                    fiscalCalendarId = "",
                    occurredAt = now,
                },
                now,
                http.TraceIdentifier));
            TenancySupport.AddStructureEvent(database, http, tenantId, "organization", organizationId, tenantId, "created", null, now);
            TenancySupport.AddStructureEvent(database, http, tenantId, "legal_entity", legalEntityId, organizationId, "created", legalEntityId, now);
            TenancySupport.AddStructureEvent(database, http, tenantId, "facility", facilityId, legalEntityId, "created", legalEntityId, now);
            TenancySupport.AddStructureEvent(database, http, tenantId, "warehouse", warehouseId, facilityId, "created", legalEntityId, now);
            TenancySupport.AddStructureEvent(database, http, tenantId, "storage_location", storageLocationId, warehouseId, "created", legalEntityId, now);

            foreach (var documentSeries in series)
            {
                TenancySupport.AddDocumentSeriesConfiguredEvent(database, http, documentSeries);
            }

            EnqueueTenantProvisioningRequested(database, http, tenant, legalEntityId, actorUserId);

            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var replay = await database.Tenants
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.ProvisioningRequestKey == requestKey, cancellationToken);

            if (replay is null)
            {
                throw new Rejection(RejectionCodes.PLATFORM_CODE_CONFLICT, "The provisioning codes already exist.");
            }

            var replayed = await ReplayAsync(database, replay, legalName, countryCode, timeZone, baseCurrency, cancellationToken);
            var replayLegalEntityId = await FirstLegalEntityIdAsync(database, replay.Id, cancellationToken);
            EnqueueTenantProvisioningRequested(database, http, replay, replayLegalEntityId, actorUserId);
            await database.SaveChangesAsync(cancellationToken);

            return replayed;
        }

        database.AuditRecords.Add(TenancySupport.Record(http, tenantId, legalEntityId, actorUserId, "tenant", tenantId, "membership.created", "Membership", membership.Id, null, new { userId = actorUserId, roleCode = "tenant-admin" }));
        database.AuditRecords.Add(TenancySupport.Record(http, tenantId, legalEntityId, actorUserId, "tenant", tenantId, "provisioned", "Tenant", tenantId, null, tenant));
        database.AuditRecords.Add(TenancySupport.Record(http, tenantId, legalEntityId, actorUserId, "organization", organizationId, "created", "Organization", organizationId, null, organization));
        database.AuditRecords.Add(TenancySupport.Record(http, tenantId, legalEntityId, actorUserId, "legal-entity", legalEntityId, "created", "LegalEntity", legalEntityId, null, legalEntity));
        database.AuditRecords.Add(TenancySupport.Record(http, tenantId, legalEntityId, actorUserId, "facility", facilityId, "created", "Facility", facilityId, null, facility));
        database.AuditRecords.Add(TenancySupport.Record(http, tenantId, legalEntityId, actorUserId, "warehouse", warehouseId, "created", "Warehouse", warehouseId, null, warehouse));

        foreach (var documentSeries in series)
        {
            database.AuditRecords.Add(TenancySupport.Record(http, tenantId, legalEntityId, actorUserId, "document-series", documentSeries.Id, "created", "DocumentSeries", documentSeries.Id, null, documentSeries));
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Created(
            $"/api/v1/tenants/{tenant.Id}",
            new ProvisioningResult(tenantId, organizationId, legalEntityId, facilityId, warehouseId, storageLocationId));
    }
}
