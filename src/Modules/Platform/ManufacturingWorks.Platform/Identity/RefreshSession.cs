using Microsoft.AspNetCore.Http;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Identity;

public sealed record SessionRefreshRequest(string RefreshToken);

public static class RefreshSession
{
    public static async Task<IResult> Handle(
        PlatformDbContext database,
        TokenIssuer tokenIssuer,
        AuthOptions options,
        SessionRefreshRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SESSION_EXPIRED, "The refresh token is not valid.");
        }

        var now = DateTimeOffset.UtcNow;
        var refreshTokenHash = TokenIssuer.HashRefreshToken(request.RefreshToken);
        var session = await database.Sessions
            .FirstOrDefaultAsync(x => x.RefreshTokenHash == refreshTokenHash, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_SESSION_EXPIRED, "The refresh token is not valid.");

        if (session.RevokedAt is not null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
        }

        if (!await database.Users.AnyAsync(x => x.Id == session.UserId && x.IsActive, cancellationToken))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
        }

        if (session.TenantId is { } tenantId)
        {
            if (!await database.Tenants.AnyAsync(x => x.Id == tenantId && x.Status == PlatformStatuses.Active, cancellationToken))
            {
                throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
            }

            if (session.MembershipId is { } membershipId
                && !await database.Memberships.AnyAsync(
                    x => x.Id == membershipId
                        && x.TenantId == tenantId
                        && x.Status == PlatformStatuses.Active,
                    cancellationToken))
            {
                throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
            }
        }
        else if (session.MembershipId is not null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
        }

        var settings = session.TenantId is { } settingsTenantId
            ? await database.TenantSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == settingsTenantId, cancellationToken)
            : null;

        var accessMinutes = settings?.AccessTokenMinutes ?? options.AccessTokenMinutes;
        var refreshHours = settings?.RefreshTokenHours ?? options.RefreshTokenHours;
        var idleMinutes = settings?.IdleTimeoutMinutes ?? options.IdleMinutes;
        var refreshPolicyExpiresAt = session.IssuedAt + TimeSpan.FromHours(refreshHours);
        var idlePolicyExpiresAt = session.LastActivityAt + TimeSpan.FromMinutes(idleMinutes);
        var refreshExpiresAt = session.RefreshExpiresAt < refreshPolicyExpiresAt
            ? session.RefreshExpiresAt
            : refreshPolicyExpiresAt;

        if (now >= session.RefreshExpiresAt
            || now >= refreshPolicyExpiresAt
            || now >= session.IdleExpiresAt
            || now >= idlePolicyExpiresAt)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SESSION_EXPIRED, "The session expired.");
        }

        var roleCodes = await SessionPermissions.RoleCodes(database, session, cancellationToken);
        var accessToken = tokenIssuer.IssueAccessToken(
            session.Id,
            session.UserId,
            session.TenantId,
            session.MembershipId,
            session.Scope,
            RoleCatalog.PermissionsFor(roleCodes),
            now,
            TimeSpan.FromMinutes(accessMinutes));
        var refreshToken = TokenIssuer.CreateRefreshToken();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Entry(session).CurrentValues.SetValues(session with
        {
            RefreshTokenHash = TokenIssuer.HashRefreshToken(refreshToken),
            AccessIssuedAt = now,
            AccessExpiresAt = accessToken.ExpiresAt,
            RefreshExpiresAt = refreshExpiresAt,
            IdleExpiresAt = now + TimeSpan.FromMinutes(idleMinutes),
            LastActivityAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(new SessionTokensResponse(
            accessToken.Token,
            accessToken.ExpiresAt,
            refreshToken,
            refreshExpiresAt));
    }
}
