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

        if (now >= session.RefreshExpiresAt || now >= session.IdleExpiresAt)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SESSION_EXPIRED, "The session expired.");
        }

        if (!await database.Users.AnyAsync(x => x.Id == session.UserId && x.IsActive, cancellationToken))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
        }

        if (session.MembershipId is { } membershipId
            && !await database.Memberships.AnyAsync(x => x.Id == membershipId && x.Status == PlatformStatuses.Active, cancellationToken))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SESSION_REVOKED, "The session was revoked.");
        }

        var roleCodes = await SessionPermissions.RoleCodes(database, session, cancellationToken);
        var accessToken = tokenIssuer.IssueAccessToken(
            session.Id,
            session.UserId,
            session.TenantId,
            session.MembershipId,
            session.Scope,
            RoleCatalog.PermissionsFor(roleCodes),
            now);
        var refreshToken = TokenIssuer.CreateRefreshToken();
        var refreshExpiresAt = session.RefreshExpiresAt;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Entry(session).CurrentValues.SetValues(session with
        {
            RefreshTokenHash = TokenIssuer.HashRefreshToken(refreshToken),
            AccessExpiresAt = accessToken.ExpiresAt,
            RefreshExpiresAt = refreshExpiresAt,
            IdleExpiresAt = now + options.IdleWindow,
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
