using System.Security.Claims;

namespace ManufacturingWorks.SharedKernel;

public static class SessionClaims
{
    public const string UserId = "sub";
    public const string TenantId = "tenant";
    public const string MembershipId = "mem";
    public const string Scope = "scope";
    public const string Permission = "perm";
    public const string SessionId = "sid";
    public const string PlatformScope = "platform";
    public const string TenantScope = "tenant";
}

public sealed record SessionIdentity(
    Guid UserId,
    Guid? TenantId,
    Guid? MembershipId,
    bool IsPlatformOperator,
    IReadOnlySet<string> Permissions)
{
    public Guid RequiredTenantId =>
        TenantId ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The request carries no tenant in its session.");

    public Guid RequiredMembershipId =>
        MembershipId ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The request carries no membership in its session.");

    public bool Holds(string permission) => Permissions.Contains(permission);

    public void Demand(string permission)
    {
        if (!Holds(permission))
        {
            throw new Rejection(RejectionCodes.PLATFORM_PERMISSION_DENIED, $"The session does not hold {permission}.");
        }
    }
}

public static class SessionPrincipal
{
    public static SessionIdentity Session(this ClaimsPrincipal principal) => new(
        Guid.Parse(principal.FindFirstValue(SessionClaims.UserId) ?? throw Unauthenticated()),
        ParseOrNull(principal.FindFirstValue(SessionClaims.TenantId)),
        ParseOrNull(principal.FindFirstValue(SessionClaims.MembershipId)),
        principal.FindFirstValue(SessionClaims.Scope) == SessionClaims.PlatformScope,
        principal.FindAll(SessionClaims.Permission).Select(c => c.Value).ToHashSet(StringComparer.Ordinal));

    private static Guid? ParseOrNull(string? value) =>
        Guid.TryParse(value, out var parsed) ? parsed : null;

    private static Rejection Unauthenticated() =>
        new(RejectionCodes.PLATFORM_SESSION_EXPIRED, "The session carries no subject.");
}
