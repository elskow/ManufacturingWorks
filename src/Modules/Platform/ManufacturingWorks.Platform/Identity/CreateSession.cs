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
        var memberships = await SessionIssuer.ActiveMemberships(database, user.Id, cancellationToken);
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

        var response = await SessionIssuer.IssueAsync(
            database,
            tokenIssuer,
            options,
            user,
            membership,
            platformRoleCodes,
            settings,
            now,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(response);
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

}
