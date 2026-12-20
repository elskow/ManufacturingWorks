using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Platform.Access;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Tenancy;

internal static partial class ProvisionTenant
{
    internal sealed record Request(
        string? LegalName,
        string? CountryCode,
        string? TimeZone,
        string? BaseCurrency,
        string? ProvisioningRequestKey);

    private static async Task EnsureFoundationAsync(
        PlatformDbContext database,
        ITenantAccountingProvisioning accounting,
        HttpContext http,
        Tenant tenant,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var legalEntity = await database.LegalEntities
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenant.Id, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_PROVISIONING_INCOMPLETE,
                "The tenant has no legal entity to provision its accounting foundation.");

        if (!await database.TenantSettings.AnyAsync(x => x.TenantId == tenant.Id, cancellationToken))
        {
            database.TenantSettings.Add(new TenantSettings
            {
                TenantId = tenant.Id,
                Version = 1,
                MfaPolicy = "optional",
                DefaultTimeZone = tenant.TimeZone,
                AccessTokenMinutes = 15,
                RefreshTokenHours = 8,
                IdleTimeoutMinutes = 30,
                AttachmentMimeAllowlist = ["application/pdf", "image/png", "image/jpeg"],
            });

            await database.SaveChangesAsync(cancellationToken);
        }

        var now = DateTimeOffset.UtcNow;
        var membership = await database.Memberships
            .FirstOrDefaultAsync(
                x => x.TenantId == tenant.Id && x.UserId == actorUserId,
                cancellationToken);

        if (membership is null)
        {
            membership = new Membership
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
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

            database.Memberships.Add(membership);
            database.RoleAssignments.Add(assignment);
            AccessSupport.AddRoleAssignmentChangedEvent(
                database,
                http,
                tenant.Id,
                actorUserId,
                assignment.RoleCode,
                assignment.ScopeType,
                assignment.ScopeId,
                "created",
                assignment.EffectiveFrom);

            await database.SaveChangesAsync(cancellationToken);

            await TenancySupport.AuditAsync(
                database,
                http,
                tenant.Id,
                legalEntity.Id,
                actorUserId,
                "tenant",
                tenant.Id,
                "membership.created",
                "Membership",
                membership.Id,
                null,
                new { userId = actorUserId, roleCode = "tenant-admin" },
                cancellationToken);
        }

        var provisionDate = TenancySupport.ProvisionDate(tenant.TimeZone);

        await accounting.Provision(
            new TenantAccountingProvisionRequest(
                tenant.Id,
                legalEntity.Id,
                tenant.BaseCurrency,
                tenant.TimeZone,
                provisionDate,
                actorUserId),
            cancellationToken);
    }

    private sealed record ProvisioningResult(
        Guid TenantId,
        Guid OrganizationId,
        Guid LegalEntityId,
        Guid FacilityId,
        Guid WarehouseId,
        Guid StorageLocationId);

    private static async Task<IResult> ReplayAsync(
        PlatformDbContext database,
        Tenant existing,
        string legalName,
        string countryCode,
        string timeZone,
        string baseCurrency,
        CancellationToken cancellationToken)
    {
        if (existing.LegalName != legalName
            || existing.CountryCode != countryCode
            || existing.TimeZone != timeZone
            || existing.BaseCurrency != baseCurrency)
        {
            throw new Rejection(RejectionCodes.PLATFORM_PROVISIONING_KEY_REUSED, "The provisioning request key is bound to a different payload.");
        }

        var scope = await ScopeIdentifiersAsync(database, existing.Id, cancellationToken);

        return Results.Ok(scope);
    }

    private static async Task<ProvisioningResult> ScopeIdentifiersAsync(
        PlatformDbContext database,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var organizationId = await database.Organizations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Code == "HQ")
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var legalEntityId = await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Code == "LE1")
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var warehouse = await database.Warehouses
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Code == "MAIN")
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.FacilityId })
            .FirstOrDefaultAsync(cancellationToken);

        var warehouseId = warehouse?.Id ?? Guid.Empty;
        var facilityId = warehouse?.FacilityId ?? Guid.Empty;

        if (facilityId == Guid.Empty && legalEntityId != Guid.Empty)
        {
            facilityId = await database.Facilities
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId)
                .OrderBy(x => x.CreatedAt)
                .Select(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var storageLocationId = await database.StorageLocations
            .AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && x.IsDefault)
            .Select(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (organizationId == Guid.Empty
            || legalEntityId == Guid.Empty
            || facilityId == Guid.Empty
            || warehouseId == Guid.Empty
            || storageLocationId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_PROVISIONING_INCOMPLETE,
                "The tenant lacks one of the scope identifiers created by provisioning.");
        }

        return new ProvisioningResult(tenantId, organizationId, legalEntityId, facilityId, warehouseId, storageLocationId);
    }

}

internal static partial class ListTenants
{
}

internal static partial class GetTenant
{
}
