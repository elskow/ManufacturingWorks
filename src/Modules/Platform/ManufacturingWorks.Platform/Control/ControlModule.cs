using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Control;

public static class ControlModule
{
    public static IServiceCollection AddControlModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<IDocumentNumbering, DocumentNumbering>();
        services.AddScoped<IAuditTrail, AuditTrail>();
        services.AddScoped<IPermissionEvaluator, PermissionEvaluator>();

        return services;
    }

    public static IEndpointRouteBuilder MapControlModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapPost("/authorization/check", AuthorizationCheckEndpoint.Handle);
        group.MapGet("/audit-records", AuditRecordQueryEndpoint.Handle);
        group.MapGet("/document-series", DocumentSeriesListEndpoint.Handle);
        group.MapPatch("/document-series/{documentSeriesId:guid}", DocumentSeriesPatchEndpoint.Handle);

        return app;
    }
}
