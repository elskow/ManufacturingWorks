using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Platform.Integrations;

public static class PlatformIntegrationAuthenticationExtensions
{
    public static IApplicationBuilder UsePlatformIntegrationAuthentication(this IApplicationBuilder app) =>
        app.UseMiddleware<PlatformIntegrationAuthenticationMiddleware>();
}

internal sealed class PlatformIntegrationAuthenticationMiddleware(
    PlatformDbContext database,
    ApiKeyRateLimiter rateLimiter,
    IServiceScopeFactory scopeFactory,
    ILogger<PlatformIntegrationAuthenticationMiddleware> logger) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var token = ApiKeyToken(context);

        if (token is null)
        {
            await next(context);
            return;
        }

        if (!ServiceAccountValidation.TryParseKeyToken(token, out var keyId, out var secret))
        {
            throw InvalidKey();
        }

        var now = DateTimeOffset.UtcNow;
        var key = await database.ApiKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == keyId, context.RequestAborted);

        if (key is null || !TokenIssuer.OpaqueTokenMatches(secret, key.KeyHash))
        {
            throw InvalidKey();
        }

        if (key.RevokedAt is not null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_API_KEY_REVOKED, "The API key was revoked.");
        }

        if (key.ExpiresAt is { } expiresAt && expiresAt <= now)
        {
            throw new Rejection(RejectionCodes.PLATFORM_API_KEY_EXPIRED, "The API key expired.");
        }

        var account = await database.ServiceAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == key.ServiceAccountId && x.TenantId == key.TenantId, context.RequestAborted);

        if (account is null)
        {
            throw InvalidKey();
        }

        if (account.Status != ServiceAccountStatuses.Active)
        {
            throw new Rejection(RejectionCodes.PLATFORM_API_KEY_INVALID, "The service account is revoked.");
        }

        if (!account.AllLegalEntities && account.LegalEntityIds.Length == 0)
        {
            throw InvalidKey();
        }

        var tenantActive = await database.Tenants
            .AsNoTracking()
            .AnyAsync(x => x.Id == key.TenantId && x.Status == PlatformStatuses.Active, context.RequestAborted);

        if (!tenantActive)
        {
            throw InvalidKey();
        }

        if (!ServiceAccountValidation.IsIpAllowed(context.Connection.RemoteIpAddress, account.AllowedIpRanges))
        {
            throw new Rejection(RejectionCodes.PLATFORM_API_KEY_IP_FORBIDDEN, "The API key is not allowed from this network address.");
        }

        var rateDecision = rateLimiter.Acquire(key.Id, now);

        if (!rateDecision.Allowed)
        {
            context.Response.Headers.RetryAfter = Math.Ceiling(rateDecision.RetryAfter.TotalSeconds)
                .ToString("0", CultureInfo.InvariantCulture);
            await RejectionProblem.Create(
                    context,
                    new Rejection(RejectionCodes.PLATFORM_API_KEY_RATE_LIMITED, "The API key exceeded its request rate limit."),
                    StatusCodes.Status429TooManyRequests)
                .ExecuteAsync(context);
            return;
        }

        context.User = Principal(account);
        var method = context.Request.Method;
        var path = context.Request.Path.Value ?? "";
        var statusCode = StatusCodes.Status500InternalServerError;

        try
        {
            await next(context);
            statusCode = context.Response.StatusCode;
        }
        catch (Rejection rejection)
        {
            statusCode = RejectionProblem.StatusFor(rejection.Code);
            throw;
        }
        finally
        {
            await RecordRequestAsync(account.TenantId, key.Id, account.Id, method, path, statusCode);
        }
    }

    private static string? ApiKeyToken(HttpContext context)
    {
        var authorization = context.Request.Headers.Authorization.ToString().Trim();

        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var bearer = authorization["Bearer ".Length..].Trim();

            if (bearer.StartsWith(ServiceAccountValidation.KeyTokenPrefix, StringComparison.Ordinal))
            {
                return bearer;
            }
        }

        if (context.User.Identity?.IsAuthenticated == true)
        {
            return null;
        }

        var apiKey = context.Request.Headers["X-API-Key"].ToString().Trim();

        return apiKey.Length == 0 ? null : apiKey;
    }

    private static ClaimsPrincipal Principal(ServiceAccount account)
    {
        var claims = new List<Claim>
        {
            new(SessionClaims.UserId, account.Id.ToString()),
            new(SessionClaims.ServiceAccountId, account.Id.ToString()),
            new(SessionClaims.TenantId, account.TenantId.ToString()),
            new(SessionClaims.Scope, SessionClaims.TenantScope),
        };

        claims.AddRange(account.Permissions.Select(permission => new Claim(SessionClaims.Permission, permission)));

        if (!account.AllLegalEntities)
        {
            claims.AddRange(account.LegalEntityIds.Select(id => new Claim(SessionClaims.AllowedLegalEntityId, id.ToString())));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "ApiKey"));
    }

    private async Task RecordRequestAsync(
        Guid tenantId,
        Guid apiKeyId,
        Guid serviceAccountId,
        string method,
        string path,
        int statusCode)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await using var scope = scopeFactory.CreateAsyncScope();
            var scopedDatabase = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var now = DateTimeOffset.UtcNow;

            await scopedDatabase.ApiKeys
                .Where(x => x.Id == apiKeyId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.LastUsedAt, now),
                    timeout.Token);

            scopedDatabase.IntegrationRequestLogs.Add(new IntegrationRequestLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ApiKeyId = apiKeyId,
                ServiceAccountId = serviceAccountId,
                Method = Truncate(method, 16),
                Path = Truncate(path, 2048),
                StatusCode = statusCode,
                OccurredAt = now,
            });
            await scopedDatabase.SaveChangesAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "API key request usage could not be recorded for key {ApiKeyId}.", apiKeyId);
        }
    }

    private static string Truncate(string value, int maximum) =>
        value.Length <= maximum ? value : value[..maximum];

    private static Rejection InvalidKey() =>
        new(RejectionCodes.PLATFORM_API_KEY_INVALID, "The API key is missing, invalid, or revoked.");
}
