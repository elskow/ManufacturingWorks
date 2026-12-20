using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Identity;

internal static class SessionIssuer
{
    internal static async Task<SessionResponse> IssueAsync(
        PlatformDbContext database,
        TokenIssuer tokenIssuer,
        AuthOptions options,
        AppUser user,
        Membership? membership,
        IReadOnlyList<string> platformRoleCodes,
        TenantSettings? settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        string scope;
        Guid? tenant = null;
        Guid? membershipId = null;
        IReadOnlyList<string> permissions;

        if (membership is not null)
        {
            var roleCodes = await SessionPermissions.MembershipRoleCodes(database, membership.Id, cancellationToken);

            scope = SessionClaims.TenantScope;
            tenant = membership.TenantId;
            membershipId = membership.Id;
            permissions = RoleCatalog.PermissionsFor(roleCodes);
        }
        else
        {
            scope = SessionClaims.PlatformScope;
            permissions = RoleCatalog.PermissionsFor(platformRoleCodes);
        }

        var accessMinutes = settings?.AccessTokenMinutes ?? options.AccessTokenMinutes;
        var refreshHours = settings?.RefreshTokenHours ?? options.RefreshTokenHours;
        var idleMinutes = settings?.IdleTimeoutMinutes ?? options.IdleMinutes;
        var sessionId = Guid.NewGuid();
        var refreshToken = TokenIssuer.CreateRefreshToken();
        var accessToken = tokenIssuer.IssueAccessToken(
            sessionId,
            user.Id,
            tenant,
            membershipId,
            scope,
            permissions,
            now,
            TimeSpan.FromMinutes(accessMinutes));

        var session = new UserSession
        {
            Id = sessionId,
            UserId = user.Id,
            TenantId = tenant,
            MembershipId = membershipId,
            Scope = scope,
            RefreshTokenHash = TokenIssuer.HashRefreshToken(refreshToken),
            IssuedAt = now,
            AccessIssuedAt = now,
            AccessExpiresAt = accessToken.ExpiresAt,
            RefreshExpiresAt = now + TimeSpan.FromHours(refreshHours),
            IdleExpiresAt = now + TimeSpan.FromMinutes(idleMinutes),
            LastActivityAt = now,
        };

        database.Sessions.Add(session);
        await database.SaveChangesAsync(cancellationToken);

        return new SessionResponse(
            session.Id,
            session.UserId,
            session.Scope,
            session.TenantId,
            session.MembershipId,
            session.IssuedAt,
            session.RefreshExpiresAt,
            session.IdleExpiresAt,
            session.RevokedAt,
            new SessionTokensResponse(
                accessToken.Token,
                accessToken.ExpiresAt,
                refreshToken,
                session.RefreshExpiresAt));
    }

    internal static Task<List<Membership>> ActiveMemberships(
        PlatformDbContext database,
        Guid userId,
        CancellationToken cancellationToken) =>
        database.Memberships
            .AsNoTracking()
            .Where(x => x.UserId == userId
                && x.Status == PlatformStatuses.Active
                && database.Tenants.Any(tenant => tenant.Id == x.TenantId && tenant.Status == PlatformStatuses.Active))
            .ToListAsync(cancellationToken);
}
