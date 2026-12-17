using System.Security.Claims;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Platform.Identity;

internal static class SessionContext
{
    public static Guid SessionId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(SessionClaims.SessionId), out var sessionId)
            ? sessionId
            : throw new Rejection(RejectionCodes.PLATFORM_SESSION_EXPIRED, "The session carries no identifier.");
}
