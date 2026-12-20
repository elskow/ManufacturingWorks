using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Identity;

internal static class SessionPermissions
{
    public static Task<List<string>> PlatformRoleCodes(
        PlatformDbContext database,
        Guid userId,
        CancellationToken cancellationToken) =>
        database.RoleAssignments
            .AsNoTracking()
            .Where(x => x.MembershipId == null && x.ScopeType == "platform" && x.UserId == userId && x.EffectiveFrom <= DateTimeOffset.UtcNow)
            .Select(x => x.RoleCode)
            .Distinct()
            .ToListAsync(cancellationToken);

    public static Task<List<string>> MembershipRoleCodes(
        PlatformDbContext database,
        Guid membershipId,
        CancellationToken cancellationToken) =>
        database.RoleAssignments
            .AsNoTracking()
            .Where(x => x.MembershipId == membershipId && x.EffectiveFrom <= DateTimeOffset.UtcNow)
            .Select(x => x.RoleCode)
            .Distinct()
            .ToListAsync(cancellationToken);

    public static Task<List<string>> RoleCodes(
        PlatformDbContext database,
        UserSession session,
        CancellationToken cancellationToken) =>
        session.Scope == SessionClaims.PlatformScope
            ? PlatformRoleCodes(database, session.UserId, cancellationToken)
            : session.MembershipId is { } membershipId
                ? MembershipRoleCodes(database, membershipId, cancellationToken)
                : Task.FromResult(new List<string>());
}
