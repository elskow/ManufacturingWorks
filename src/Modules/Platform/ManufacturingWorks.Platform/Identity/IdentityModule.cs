using ManufacturingWorks.SharedKernel;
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
        services.AddScoped<IPasswordResetMailer, SmtpPasswordResetMailer>();

        return services;
    }

    public static IEndpointRouteBuilder MapIdentityModule(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/sessions", CreateSession.Handle)
            .Produces<SessionResponse>()
            .AllowAnonymous();
        app.MapPost("/api/v1/auth/password-reset/request", PasswordResetRequestEndpoint.Handle)
            .Produces(StatusCodes.Status202Accepted)
            .AllowAnonymous();
        app.MapPost("/api/v1/auth/password-reset/confirm", PasswordResetConfirmEndpoint.Handle)
            .Produces(StatusCodes.Status204NoContent)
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
        app.MapGet("/api/v1/sessions", Sessions.List.Handle)
            .Produces<PageView<SessionView>>()
            .WithPaging()
            .RequireAuthorization();
        app.MapDelete("/api/v1/sessions/{sessionId:guid}", Sessions.Revoke.Handle)
            .Produces(StatusCodes.Status204NoContent)
            .RequireAuthorization();

        return app;
    }
}
