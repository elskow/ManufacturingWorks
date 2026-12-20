using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Tenancy;

public sealed class DepartmentDirectory(PlatformDbContext database) : IDepartmentDirectory
{
    public async Task<DepartmentSnapshot?> GetAsync(
        Guid tenantId,
        Guid departmentId,
        CancellationToken cancellationToken)
    {
        var department = await database.Departments
            .AsNoTracking()
            .Where(x => x.Id == departmentId && x.TenantId == tenantId)
            .Select(x => new DepartmentSnapshot(
                x.Id,
                x.Code,
                x.Name,
                x.Status == PlatformStatuses.Active,
                x.LegalEntityId,
                x.FacilityId))
            .SingleOrDefaultAsync(cancellationToken);

        return department;
    }

    public async Task<bool> EnsureActiveAsync(
        Guid tenantId,
        Guid departmentId,
        IReadOnlyCollection<Guid> legalEntityIds,
        CancellationToken cancellationToken)
    {
        if (departmentId == Guid.Empty || legalEntityIds.Count == 0)
        {
            return false;
        }

        var snapshot = await GetAsync(tenantId, departmentId, cancellationToken);

        return snapshot is not null
            && snapshot.IsActive
            && legalEntityIds.Contains(snapshot.LegalEntityId);
    }
}
