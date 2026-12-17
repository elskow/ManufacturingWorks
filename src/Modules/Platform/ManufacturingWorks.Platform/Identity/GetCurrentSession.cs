using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Identity;

public static class GetCurrentSession
{
    public static async Task<IResult> Handle(
        ClaimsPrincipal user,
        PlatformDbContext database,
        CancellationToken cancellationToken)
    {
        var sessionId = SessionContext.SessionId(user);
        var now = DateTimeOffset.UtcNow;
        var session = await database.Sessions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == sessionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_SESSION_EXPIRED, "The session does not exist.");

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

        return Results.Ok(new CurrentSessionResponse(
            session.Id,
            session.UserId,
            session.Scope,
            session.TenantId,
            session.MembershipId,
            session.IssuedAt,
            session.RefreshExpiresAt,
            session.IdleExpiresAt,
            session.RevokedAt));
    }
}
