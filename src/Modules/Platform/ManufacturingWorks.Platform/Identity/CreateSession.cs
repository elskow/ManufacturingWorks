using Microsoft.AspNetCore.Http;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Identity;

public sealed record SessionCreateRequest(string Email, string Password, string? TotpCode, Guid? TenantId, string? Scope);

public static class CreateSession
{
    private const int MaximumFailedAttempts = 5;
    private static readonly TimeSpan LockoutWindow = TimeSpan.FromMinutes(15);

    public static async Task<IResult> Handle(
        PlatformDbContext database,
        PasswordHashing hashing,
        TokenIssuer tokenIssuer,
        AuthOptions options,
        SessionCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The email address or password is incorrect.");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;
        var user = await database.Users.FirstOrDefaultAsync(x => x.Email.ToLower() == email, cancellationToken);

        if (user is null || !user.IsActive)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The email address or password is incorrect.");
        }

        if (user.LockedUntil is { } lockedUntil && lockedUntil > now)
        {
            throw new Rejection(RejectionCodes.PLATFORM_ACCOUNT_LOCKED, "The account is locked after repeated failed sign-ins.");
        }

        if (!hashing.Verify(request.Password, user.PasswordHash))
        {
            await RecordFailedAttempt(database, user, now, cancellationToken);
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The email address or password is incorrect.");
        }

        var platformRoleCodes = await SessionPermissions.PlatformRoleCodes(database, user.Id, cancellationToken);
        var memberships = await ActiveMemberships(database, user.Id, cancellationToken);
        var platformScopeRequested = string.Equals(
            request.Scope?.Trim(),
            SessionClaims.PlatformScope,
            StringComparison.OrdinalIgnoreCase);

        if (platformScopeRequested && platformRoleCodes.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                "The account holds no platform role for a platform session.");
        }

        Membership? membership = null;

        if (platformScopeRequested)
        {
            membership = null;
        }
        else if (request.TenantId is { } tenantId)
        {
            membership = memberships.FirstOrDefault(candidate => candidate.TenantId == tenantId)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The tenant has no active membership for this user.");
        }
        else if (memberships.Count > 1)
        {
            throw new Rejection(RejectionCodes.PLATFORM_MEMBERSHIP_SELECTION_REQUIRED, "The user holds memberships in more than one tenant; select a tenant.");
        }
        else if (memberships.Count == 1)
        {
            membership = memberships[0];
        }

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
        else if (platformRoleCodes.Count > 0)
        {
            scope = SessionClaims.PlatformScope;
            permissions = RoleCatalog.PermissionsFor(platformRoleCodes);
        }
        else
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The email address or password is incorrect.");
        }

        var sessionId = Guid.NewGuid();
        var refreshToken = TokenIssuer.CreateRefreshToken();
        var accessToken = tokenIssuer.IssueAccessToken(sessionId, user.Id, tenant, membershipId, scope, permissions, now);

        var session = new UserSession
        {
            Id = sessionId,
            UserId = user.Id,
            TenantId = tenant,
            MembershipId = membershipId,
            Scope = scope,
            RefreshTokenHash = TokenIssuer.HashRefreshToken(refreshToken),
            IssuedAt = now,
            AccessExpiresAt = accessToken.ExpiresAt,
            RefreshExpiresAt = now + options.RefreshLifetime,
            IdleExpiresAt = now + options.IdleWindow,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (user.FailedAttempts != 0 || user.LockedUntil is not null)
        {
            database.Entry(user).CurrentValues.SetValues(user with { FailedAttempts = 0, LockedUntil = null });
        }

        database.Sessions.Add(session);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(new SessionResponse(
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
                session.RefreshExpiresAt)));
    }

    private static async Task RecordFailedAttempt(
        PlatformDbContext database,
        AppUser user,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var failures = user.FailedAttempts + 1;
        var locked = failures >= MaximumFailedAttempts;

        database.Entry(user).CurrentValues.SetValues(user with
        {
            FailedAttempts = locked ? 0 : failures,
            LockedUntil = locked ? now + LockoutWindow : null,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static Task<List<Membership>> ActiveMemberships(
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
