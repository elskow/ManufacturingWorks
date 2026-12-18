using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Access;

internal enum SessionValidationStatus
{
    Active,
    Expired,
    Revoked,
}

internal sealed class SessionValidator(PlatformDbContext database, AuthOptions options)
{
    internal async Task<SessionValidationStatus> ValidateAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var session = await database.Sessions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == sessionId, cancellationToken);

        if (session is null)
        {
            return SessionValidationStatus.Expired;
        }

        if (session.RevokedAt is not null)
        {
            return SessionValidationStatus.Revoked;
        }

        if (!await database.Users.AsNoTracking().AnyAsync(x => x.Id == session.UserId && x.IsActive, cancellationToken))
        {
            return SessionValidationStatus.Revoked;
        }

        if (session.TenantId is { } tenantId)
        {
            if (!await database.Tenants.AsNoTracking().AnyAsync(
                    x => x.Id == tenantId && x.Status == PlatformStatuses.Active,
                    cancellationToken))
            {
                return SessionValidationStatus.Revoked;
            }

            if (session.MembershipId is { } membershipId
                && !await database.Memberships.AsNoTracking().AnyAsync(
                    x => x.Id == membershipId
                        && x.TenantId == tenantId
                        && x.Status == PlatformStatuses.Active,
                    cancellationToken))
            {
                return SessionValidationStatus.Revoked;
            }
        }
        else if (session.MembershipId is not null)
        {
            return SessionValidationStatus.Revoked;
        }

        var settings = session.TenantId is { } settingsTenantId
            ? await database.TenantSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == settingsTenantId, cancellationToken)
            : null;

        var accessMinutes = settings?.AccessTokenMinutes ?? options.AccessTokenMinutes;
        var refreshHours = settings?.RefreshTokenHours ?? options.RefreshTokenHours;
        var idleMinutes = settings?.IdleTimeoutMinutes ?? options.IdleMinutes;
        var accessPolicyExpiresAt = session.AccessIssuedAt + TimeSpan.FromMinutes(accessMinutes);
        var refreshPolicyExpiresAt = session.IssuedAt + TimeSpan.FromHours(refreshHours);
        var idlePolicyExpiresAt = session.LastActivityAt + TimeSpan.FromMinutes(idleMinutes);

        if (now >= session.AccessExpiresAt
            || now >= accessPolicyExpiresAt
            || now >= session.RefreshExpiresAt
            || now >= refreshPolicyExpiresAt
            || now >= session.IdleExpiresAt
            || now >= idlePolicyExpiresAt)
        {
            return SessionValidationStatus.Expired;
        }

        var idleExpiresAt = now + TimeSpan.FromMinutes(idleMinutes);

        await database.Sessions
            .Where(x => x.Id == sessionId && x.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.LastActivityAt, now)
                    .SetProperty(x => x.IdleExpiresAt, idleExpiresAt),
                cancellationToken);

        return SessionValidationStatus.Active;
    }
}

public static class SessionValidation
{
    public const string RejectionItemKey = "platform.session.rejection";

    internal static void Configure(IServiceCollection services)
    {
        services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            var events = options.Events ?? new JwtBearerEvents();
            var prior = events.OnTokenValidated;

            events.OnTokenValidated = async context =>
            {
                if (prior is not null)
                {
                    await prior(context);
                }

                var raw = context.Principal?.FindFirstValue(SessionClaims.SessionId);
                var status = SessionValidationStatus.Expired;

                if (Guid.TryParse(raw, out var sessionId))
                {
                    status = await context.HttpContext.RequestServices
                        .GetRequiredService<SessionValidator>()
                        .ValidateAsync(sessionId, context.HttpContext.RequestAborted);
                }

                if (status == SessionValidationStatus.Active)
                {
                    return;
                }

                var code = status == SessionValidationStatus.Revoked
                    ? RejectionCodes.PLATFORM_SESSION_REVOKED
                    : RejectionCodes.PLATFORM_SESSION_EXPIRED;

                context.HttpContext.Items[RejectionItemKey] = code;
                context.Fail(code);
            };

            options.Events = events;
        });
    }
}
