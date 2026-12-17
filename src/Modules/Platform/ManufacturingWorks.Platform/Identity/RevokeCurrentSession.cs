using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Identity;

public static class RevokeCurrentSession
{
    public static async Task<IResult> Handle(
        ClaimsPrincipal user,
        PlatformDbContext database,
        CancellationToken cancellationToken)
    {
        var sessionId = SessionContext.SessionId(user);
        var session = await database.Sessions
            .FirstOrDefaultAsync(x => x.Id == sessionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_SESSION_EXPIRED, "The session does not exist.");

        if (session.RevokedAt is null)
        {
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

            database.Entry(session).CurrentValues.SetValues(session with { RevokedAt = DateTimeOffset.UtcNow });

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return Results.NoContent();
    }
}
