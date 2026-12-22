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

    private static void EnqueueTenantProvisioningRequested(
        PlatformDbContext database,
        HttpContext http,
        Tenant tenant,
        Guid legalEntityId,
        Guid actorUserId)
    {
        var eventId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        PlatformOutbox.Add(database, PlatformOutbox.Create(
            tenant.Id,
            eventId,
            Control.ProvisioningConsumer.TenantProvisioningRequested,
            new
            {
                eventId,
                tenantId = tenant.Id,
                legalEntityId,
                baseCurrency = tenant.BaseCurrency,
                timeZone = tenant.TimeZone,
                provisionDate = TenancySupport.ProvisionDate(tenant.TimeZone).ToString("yyyy-MM-dd"),
                actorUserId,
                occurredAt = now,
            },
            now,
            http.TraceIdentifier));
    }

    private static async Task<Guid> FirstLegalEntityIdAsync(
        PlatformDbContext database,
        Guid tenantId,
        CancellationToken cancellationToken) =>
        await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Code == "LE1")
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

    internal sealed record ProvisioningResult(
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
