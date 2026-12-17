using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Access;

internal sealed class SessionValidator(PlatformDbContext database)
{
    internal Task<bool> IsActive(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;

        return database.Sessions
            .AsNoTracking()
            .AnyAsync(
                session => session.Id == sessionId
                    && session.RevokedAt == null
                    && session.IdleExpiresAt > now
                    && database.Users.Any(user => user.Id == session.UserId && user.IsActive)
                    && (session.MembershipId == null
                        || database.Memberships.Any(membership => membership.Id == session.MembershipId
                            && membership.TenantId == session.TenantId
                            && membership.Status == PlatformStatuses.Active)),
                cancellationToken);
    }
}

internal static class SessionValidation
{
    internal static void Configure(IServiceCollection services)
    {
        services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            var events = options.Events ?? new JwtBearerEvents();
            var prior = events.OnTokenValidated;

            events.OnTokenValidated = async context =>
            {
                await prior(context);

                var raw = context.Principal?.FindFirstValue(SessionClaims.SessionId);

                if (!Guid.TryParse(raw, out var sessionId)
                    || !await context.HttpContext.RequestServices
                        .GetRequiredService<SessionValidator>()
                        .IsActive(sessionId, context.HttpContext.RequestAborted))
                {
                    context.Fail("PLATFORM_SESSION_EXPIRED");
                }
            };

            options.Events = events;
        });
    }
}
