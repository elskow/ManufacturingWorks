using System.Security.Cryptography;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Access;

internal static class AccessSupport
{
    internal const string UserManage = "platform.user.manage";
    internal const string RoleAssign = "platform.role.assign";
    internal const string TenantProvision = "platform.tenant.provision";
    internal const string TenantScope = "tenant";
    internal const string PlatformScope = "platform";

    internal static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    internal static string CreateInvitationToken() =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    internal static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static bool TokenMatches(string token, string tokenHash) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(HashToken(token)),
            Encoding.ASCII.GetBytes(tokenHash));

    internal static string Email(string? value)
    {
        var email = value?.Trim().ToLowerInvariant() ?? "";
        var separator = email.IndexOf('@');

        if (email.Length is < 3 or > 254
            || email.Contains(' ')
            || separator <= 0
            || separator != email.LastIndexOf('@')
            || separator == email.Length - 1)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A valid email address is required.",
                new Dictionary<string, string> { ["email"] = "A valid email address is required." });
        }

        return email;
    }

    internal static string Password(string? value)
    {
        if (value is null || value.Length is < 12 or > 256)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The password must be between 12 and 256 characters.",
                new Dictionary<string, string> { ["password"] = "Between 12 and 256 characters." });
        }

        return value;
    }

    internal static string Role(string? value)
    {
        var roleCode = value?.Trim() ?? "";

        if (!RoleCatalog.Contains(roleCode))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ROLE_UNKNOWN,
                "The role is not part of the release catalog.",
                new Dictionary<string, string> { ["roleCode"] = "Unknown role." });
        }

        if (RoleCatalog.IsPlatformRole(roleCode))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                "The role is a platform role and cannot be granted to a tenant membership.");
        }

        return roleCode;
    }

    internal static void RequireInvitationScope(string? scopeType, Guid? scopeId, Guid tenantId)
    {
        var normalized = NormalizeScopeType(scopeType);

        if (normalized is null or TenantScope)
        {
            if (scopeId is { } explicitTenant && explicitTenant != tenantId)
            {
                throw ScopeForbidden();
            }

            return;
        }

        throw new Rejection(
            RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
            "An invitation records its role at the tenant scope.");
    }

    internal static async Task<(string ScopeType, Guid? ScopeId)> ResolveAssignmentScope(
        PlatformDbContext database,
        IPermissionEvaluator evaluator,
        string? scopeType,
        Guid? scopeId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeScopeType(scopeType);
        Guid? resolvedScopeId;
        ScopeType targetScope;

        switch (normalized)
        {
            case TenantScope:
                if (scopeId is { } explicitTenant && explicitTenant != tenantId)
                {
                    throw ScopeForbidden();
                }

                resolvedScopeId = null;
                targetScope = ScopeType.Tenant;
                break;

            case "organization":
            {
                var id = RequiredScopeId(scopeId);
                var exists = await database.Organizations
                    .AsNoTracking()
                    .AnyAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);

                if (!exists)
                {
                    throw ScopeForbidden();
                }

                resolvedScopeId = id;
                targetScope = ScopeType.Organization;
                break;
            }

            case "legal_entity":
            {
                var id = RequiredScopeId(scopeId);
                var exists = await database.LegalEntities
                    .AsNoTracking()
                    .AnyAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);

                if (!exists)
                {
                    throw ScopeForbidden();
                }

                resolvedScopeId = id;
                targetScope = ScopeType.LegalEntity;
                break;
            }

            case "facility":
            {
                var id = RequiredScopeId(scopeId);
                var exists = await database.Facilities
                    .AsNoTracking()
                    .AnyAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);

                if (!exists)
                {
                    throw ScopeForbidden();
                }

                resolvedScopeId = id;
                targetScope = ScopeType.Facility;
                break;
            }

            case "warehouse":
            {
                var id = RequiredScopeId(scopeId);
                var exists = await database.Warehouses
                    .AsNoTracking()
                    .AnyAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);

                if (!exists)
                {
                    throw ScopeForbidden();
                }

                resolvedScopeId = id;
                targetScope = ScopeType.Warehouse;
                break;
            }

            default:
                throw ScopeForbidden();
        }

        var decision = await evaluator.Evaluate(
            new PermissionRequest(RoleAssign, targetScope, resolvedScopeId ?? tenantId),
            cancellationToken);

        if (!decision.Permitted)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                "The target scope sits outside the administrator's scope.");
        }

        return (normalized!, resolvedScopeId);
    }

    internal static string? ScopeFilter(string? value)
    {
        var normalized = NormalizeScopeType(value);

        if (normalized is null)
        {
            return null;
        }

        return normalized is TenantScope or "organization" or "legal_entity" or "facility" or "warehouse"
            ? normalized
            : throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The scope type is not recognized.",
                new Dictionary<string, string> { ["scopeType"] = "Unrecognized scope type." });
    }

    internal static Guid? QueryGuid(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!Guid.TryParse(value, out var id))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be a UUID.",
                new Dictionary<string, string> { [field] = "A UUID is required." });
        }

        return id;
    }

    internal static async Task DemandTenantScopeAsync(
        IScopeAuthorizer authorizer,
        string permission,
        Guid tenantId,
        CancellationToken cancellationToken) =>
        await authorizer.DemandScope(permission, ScopeType.Tenant, tenantId, cancellationToken);

    internal static async Task<Guid> ResolveInvitationTenant(
        PlatformDbContext database,
        SessionIdentity session,
        Guid? requestedTenantId,
        CancellationToken cancellationToken)
    {
        if (session.IsPlatformOperator)
        {
            session.Demand(TenantProvision);

            var tenantId = requestedTenantId ?? throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A tenantId is required for a platform-scope invitation request.",
                new Dictionary<string, string> { ["tenantId"] = "A tenant identifier is required." });

            var active = await database.Tenants
                .AsNoTracking()
                .AnyAsync(x => x.Id == tenantId && x.Status == PlatformStatuses.Active, cancellationToken);

            if (!active)
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No active tenant matches the identifier.");
            }

            return tenantId;
        }

        session.Demand(UserManage);
        var ownTenantId = session.RequiredTenantId;

        if (requestedTenantId is { } explicitTenant && explicitTenant != ownTenantId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SCOPE_FORBIDDEN, "The tenant does not match the session.");
        }

        return ownTenantId;
    }

    internal static async Task RequireMembership(
        PlatformDbContext database,
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var member = await database.Memberships
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.UserId == userId, cancellationToken);

        if (!member)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No member matches the user identifier.");
        }
    }

    internal static async Task EnsureNotLastAdminAsync(
        PlatformDbContext database,
        Guid tenantId,
        Guid removingMembershipId,
        CancellationToken cancellationToken)
    {
        const string tenantAdminRole = "tenant-admin";
        var now = DateTimeOffset.UtcNow;
        var adminRoles = RoleCatalog.RoleCodes
            .Where(roleCode => roleCode == tenantAdminRole || RoleCatalog.Grants(roleCode, RoleAssign))
            .ToArray();
        var activeMembershipIds = await (
                from membership in database.Memberships.AsNoTracking()
                join user in database.Users.AsNoTracking() on membership.UserId equals user.Id
                where membership.TenantId == tenantId
                    && membership.Status == PlatformStatuses.Active
                    && user.IsActive
                select membership.Id)
            .ToListAsync(cancellationToken);

        if (!activeMembershipIds.Contains(removingMembershipId))
        {
            return;
        }

        var isAdmin = await database.RoleAssignments
            .AsNoTracking()
            .AnyAsync(
                x => x.MembershipId == removingMembershipId
                    && x.EffectiveFrom <= now
                    && adminRoles.Contains(x.RoleCode),
                cancellationToken);

        if (!isAdmin)
        {
            return;
        }

        var anotherAdministrator = await database.RoleAssignments
            .AsNoTracking()
            .AnyAsync(
                x => x.MembershipId != null
                    && x.MembershipId != removingMembershipId
                    && activeMembershipIds.Contains(x.MembershipId.Value)
                    && x.EffectiveFrom <= now
                    && adminRoles.Contains(x.RoleCode),
                cancellationToken);

        if (!anotherAdministrator)
        {
            throw new Rejection(RejectionCodes.PLATFORM_LAST_ADMIN, "The tenant must keep at least one active administrator membership.");
        }
    }

    internal static async Task<List<string>> RolesOf(
        PlatformDbContext database,
        Guid membershipId,
        CancellationToken cancellationToken) =>
        await database.RoleAssignments
            .AsNoTracking()
            .Where(x => x.MembershipId == membershipId)
            .Select(x => x.RoleCode)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);

    internal static async Task RevokeMembershipSessions(
        PlatformDbContext database,
        Guid membershipId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var sessions = await database.Sessions
            .Where(x => x.MembershipId == membershipId && x.RevokedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var session in sessions)
        {
            database.Entry(session).CurrentValues.SetValues(session with { RevokedAt = now });
        }
    }

    internal static async Task<List<Guid>> RevokeUserSessions(
        PlatformDbContext database,
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var sessions = await database.Sessions
            .Where(x => x.UserId == userId && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        var revokedSessionIds = new List<Guid>(sessions.Count);

        foreach (var session in sessions)
        {
            database.Entry(session).CurrentValues.SetValues(session with { RevokedAt = now });
            revokedSessionIds.Add(session.Id);
        }

        return revokedSessionIds;
    }

    internal static void AddRoleAssignmentChangedEvent(
        PlatformDbContext database,
        HttpContext http,
        Guid tenantId,
        Guid userId,
        string roleCode,
        string scopeType,
        Guid? scopeId,
        string changeType,
        DateTimeOffset effectiveFrom)
    {
        var eventId = Guid.NewGuid();

        PlatformOutbox.Add(database, PlatformOutbox.Create(
            tenantId,
            eventId,
            "RoleAssignmentChanged",
            new
            {
                eventId,
                tenantId,
                userId,
                roleCode,
                scopeType,
                scopeId,
                changeType,
                effectiveFrom,
            },
            effectiveFrom,
            http.TraceIdentifier));
    }

    private static string? NormalizeScopeType(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant().Replace('-', '_');

        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        return normalized == "legalentity" ? "legal_entity" : normalized;
    }

    private static Guid RequiredScopeId(Guid? scopeId) =>
        scopeId ?? throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "A scope identifier is required for this scope type.",
            new Dictionary<string, string> { ["scopeId"] = "A scope identifier is required." });

    private static Rejection ScopeForbidden() =>
        new(RejectionCodes.PLATFORM_SCOPE_FORBIDDEN, "The scope does not belong to the tenant.");
}
