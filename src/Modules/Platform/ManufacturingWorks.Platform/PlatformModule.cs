using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;

namespace ManufacturingWorks.Platform;

public static class PlatformModule
{
    public static IServiceCollection AddPlatform(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ILegalEntityDirectory, LegalEntityDirectory>();

        services.AddDbContext<PlatformDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Platform")));

        return services;
    }
}
