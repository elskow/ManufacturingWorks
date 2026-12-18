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
            throw new Rejection(RejectionCodes.PLATFORM_AUTHENTICATION_LOCKED, "The account is locked after repeated failed sign-ins.");
        }

        if (!hashing.Verify(request.Password, user.PasswordHash))
        {
            throw await FailedAsync(database, user, now, RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The email address or password is incorrect.", cancellationToken);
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

        if (membership is null && platformRoleCodes.Count == 0)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CREDENTIALS_INVALID, "The email address or password is incorrect.");
        }

        var settings = membership is null
            ? null
            : await database.TenantSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == membership.TenantId, cancellationToken);

        var matchedStep = await EnforceMfaAsync(database, user, settings, request.TotpCode, now, cancellationToken);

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

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (matchedStep is { } step)
        {
            var accepted = await database.Users
                .Where(x => x.Id == user.Id && (x.LastTotpStep == null || x.LastTotpStep < step))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.LastTotpStep, step)
                        .SetProperty(x => x.FailedAttempts, 0)
                        .SetProperty(x => x.LockedUntil, (DateTimeOffset?)null)
                        .SetProperty(x => x.LastFailedAttemptAt, (DateTimeOffset?)null),
                    cancellationToken);

            if (accepted == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                throw await FailedAsync(database, user, now, RejectionCodes.PLATFORM_MFA_INVALID, "The authenticator code is invalid.", cancellationToken);
            }
        }
        else if (user.FailedAttempts != 0 || user.LockedUntil is not null || user.LastFailedAttemptAt is not null)
        {
            database.Entry(user).CurrentValues.SetValues(user with
            {
                FailedAttempts = 0,
                LockedUntil = null,
                LastFailedAttemptAt = null,
            });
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

    private static async Task<long?> EnforceMfaAsync(
        PlatformDbContext database,
        AppUser user,
        TenantSettings? settings,
        string? code,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var required = string.Equals(settings?.MfaPolicy, "required", StringComparison.OrdinalIgnoreCase);
        var confirmed = user.TotpConfirmed && !string.IsNullOrWhiteSpace(user.TotpSecret);
        var supplied = !string.IsNullOrWhiteSpace(code);

        if (required && (!supplied || !confirmed))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_MFA_REQUIRED,
                "This tenant requires a confirmed authenticator code.");
        }

        if (!supplied)
        {
            return null;
        }

        if (!confirmed || !Totp.TryVerify(user.TotpSecret!, code, now, user.LastTotpStep, out var step))
        {
            throw await FailedAsync(database, user, now, RejectionCodes.PLATFORM_MFA_INVALID, "The authenticator code is invalid.", cancellationToken);
        }

        return step;
    }

    private static async Task<Rejection> FailedAsync(
        PlatformDbContext database,
        AppUser user,
        DateTimeOffset now,
        string rejectionCode,
        string message,
        CancellationToken cancellationToken)
    {
        var locked = await RecordFailedAttempt(database, user, now, cancellationToken);

        return locked
            ? new Rejection(RejectionCodes.PLATFORM_AUTHENTICATION_LOCKED, "The account is locked after repeated failed sign-ins.")
            : new Rejection(rejectionCode, message);
    }

    private static async Task<bool> RecordFailedAttempt(
        PlatformDbContext database,
        AppUser user,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var windowExpired = user.LastFailedAttemptAt is null || now - user.LastFailedAttemptAt.Value >= LockoutWindow;
        var failures = windowExpired ? 1 : user.FailedAttempts + 1;
        var locked = failures >= MaximumFailedAttempts;

        database.Entry(user).CurrentValues.SetValues(user with
        {
            FailedAttempts = failures,
            LastFailedAttemptAt = now,
            LockedUntil = locked ? now + LockoutWindow : null,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return locked;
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
