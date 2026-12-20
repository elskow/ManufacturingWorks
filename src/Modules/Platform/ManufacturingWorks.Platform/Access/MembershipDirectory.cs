using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Access;

internal sealed class MembershipDirectory(PlatformDbContext database) : IMembershipDirectory
{
    public async Task<Guid?> FindActiveMembershipIdAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken) =>
        await database.Memberships
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.UserId == userId && x.Status == PlatformStatuses.Active)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
}
