using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal sealed class FacilityDirectory(PlatformDbContext database, IHttpContextAccessor accessor)
    : IFacilityDirectory
{
    public async Task<FacilitySnapshot?> Find(Guid facilityId, CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        var tenantId = session.RequiredTenantId;

        var facility = await database.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == facilityId && x.TenantId == tenantId, cancellationToken);

        return facility is null
            ? null
            : new FacilitySnapshot(
                facility.Id,
                facility.LegalEntityId,
                facility.Code,
                string.Equals(facility.Status, PlatformStatuses.Active, StringComparison.Ordinal));
    }

    public async Task<FacilitySnapshot?> FindActiveAsync(Guid legalEntityId, CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        var tenantId = session.RequiredTenantId;
        var facility = await database.Facilities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == PlatformStatuses.Active)
            .OrderBy(x => x.Code)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return facility is null
            ? null
            : new FacilitySnapshot(
                facility.Id,
                facility.LegalEntityId,
                facility.Code,
                true);
    }
}
