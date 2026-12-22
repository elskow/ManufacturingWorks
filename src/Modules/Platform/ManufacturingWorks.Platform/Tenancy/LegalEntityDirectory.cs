using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

internal sealed class LegalEntityDirectory(PlatformDbContext database, IHttpContextAccessor accessor)
    : ILegalEntityDirectory
{
    public Task<LegalEntitySnapshot> Get(Guid legalEntityId, CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        return GetForTenant(session.RequiredTenantId, legalEntityId, cancellationToken);
    }

    public async Task<LegalEntitySnapshot> GetForTenant(Guid tenantId, Guid legalEntityId, CancellationToken cancellationToken)
    {
        var entity = await database.LegalEntities
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == legalEntityId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No legal entity matches the identifier.");

        return Snapshot(entity);
    }

    public async Task<IReadOnlyDictionary<Guid, LegalEntitySnapshot>> GetMany(
        IReadOnlyCollection<Guid> legalEntityIds,
        CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");
        var tenantId = session.RequiredTenantId;
        var ids = legalEntityIds.Distinct().ToArray();

        var entities = await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .ToListAsync(cancellationToken);

        var byId = entities.ToDictionary(x => x.Id);

        foreach (var id in ids)
        {
            if (!byId.ContainsKey(id))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No legal entity matches the identifier.");
            }
        }

        return byId.ToDictionary(x => x.Key, x => Snapshot(x.Value));
    }

    private static LegalEntitySnapshot Snapshot(LegalEntity entity) =>
        new(
            entity.Id,
            entity.CountryCode,
            entity.BaseCurrency,
            entity.TimeZone,
            entity.Status == PlatformStatuses.Active,
            entity.TaxRegistrationNumber,
            entity.IsVatRegistered,
            entity.TaxOfficeCode,
            entity.RegisteredAddress,
            entity.Name);
}
