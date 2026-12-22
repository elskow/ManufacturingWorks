using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Identity;

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<PasswordHashing>();
        services.AddSingleton<TokenIssuer>();
        services.AddSingleton(_ => configuration.GetSection("Oidc").Get<OidcOptions>() ?? new OidcOptions());
        services.AddSingleton<OidcClient>();

        return services;
    }

    public static IEndpointRouteBuilder MapIdentityModule(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/sessions", CreateSession.Handle)
            .Produces<SessionResponse>()
            .AllowAnonymous();
        app.MapPost("/api/v1/sessions/exchange", OidcEndpoints.Exchange)
            .Produces<OidcExchangeResponse>()
            .AllowAnonymous();
        app.MapGet("/api/v1/auth/oidc/login", OidcEndpoints.Login)
            .Produces(StatusCodes.Status302Found)
            .AllowAnonymous();
        app.MapGet("/api/v1/auth/oidc/callback", OidcEndpoints.Callback)
            .Produces(StatusCodes.Status302Found)
            .AllowAnonymous();
        app.MapPost("/api/v1/sessions/refresh", RefreshSession.Handle)
            .Produces<SessionTokensResponse>()
            .AllowAnonymous();
        app.MapGet("/api/v1/sessions/current", GetCurrentSession.Handle)
            .Produces<CurrentSessionResponse>()
            .RequireAuthorization();
        app.MapDelete("/api/v1/sessions/current", RevokeCurrentSession.Handle)
            .Produces(StatusCodes.Status204NoContent)
            .RequireAuthorization();

        return app;
    }
}
