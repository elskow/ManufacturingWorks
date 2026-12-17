using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Identity;

internal static class DevEndpoints
{
    internal static IEndpointRouteBuilder MapDevEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/dev/health", ProbeAsync).AllowAnonymous();
        return app;
    }

    private static async Task<IResult> ProbeAsync(
        IWebHostEnvironment environment,
        IConfiguration configuration,
        DevProbe probe)
    {
        if (!environment.IsDevelopment() || !configuration.GetValue<bool>("Demo:ShowDevPanel"))
        {
            return Results.NotFound();
        }

        return Results.Ok(await probe.ReadAsync());
    }
}
