using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal sealed class LegalEntityDirectory(PlatformDbContext database, IHttpContextAccessor accessor)
    : ILegalEntityDirectory
{
    public async Task<LegalEntitySnapshot> Get(Guid legalEntityId, CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The call carries no session.");

        var tenantId = session.RequiredTenantId;

        var entity = await database.LegalEntities
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == legalEntityId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The legal entity is outside the session tenant.");

        return new LegalEntitySnapshot(
            entity.Id,
            entity.CountryCode,
            entity.BaseCurrency,
            entity.TimeZone,
            entity.Status == "active");
    }
}
