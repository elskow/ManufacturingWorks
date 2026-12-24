using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Access;
using ManufacturingWorks.Platform.Control;
using ManufacturingWorks.Platform.Integrations;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Platform;

public static class PlatformModule
{
    public static IServiceCollection AddPlatform(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ILegalEntityDirectory, LegalEntityDirectory>();
        services.AddScoped<IFacilityDirectory, FacilityDirectory>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IWarehouseDirectory, WarehouseDirectory>();
        services.AddScoped<IDepartmentDirectory, DepartmentDirectory>();

        services.AddDbContextPool<PlatformDbContext>(
            options => options.UseNpgsql(configuration.GetConnectionString("Platform")),
            poolSize: 64);
        services.AddOutboxFeed<PlatformDbContext, OutboxMessage>("Platform");

        services
            .AddHttpClient(WebhookOutbound.ClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10);
            })
            .ConfigurePrimaryHttpMessageHandler(provider =>
            {
                var development = provider.GetRequiredService<IHostEnvironment>().IsDevelopment();

                return new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    UseProxy = false,
                    ConnectCallback = (context, cancellationToken) =>
                        WebhookOutbound.ConnectAsync(context, development, cancellationToken),
                };
            });

        services.AddScoped<WebhookSender>();
        services.AddScoped<IInboundIntegrationInbox, InboundIntegrationInbox>();
        services.AddScoped<IExternalReferenceRegistry, ExternalReferenceRegistry>();
        services.AddSingleton<ApiKeyRateLimiter>();
        services.AddScoped<PlatformIntegrationAuthenticationMiddleware>();
        services.AddScoped<IAttachmentEntityValidator, PlatformAttachmentEntityValidator>();
        services.AddScoped<ITenantExportContributor, PlatformTenantExportContributor>();
        services.AddScoped<IAttachmentDirectory, PlatformAttachmentDirectory>();
        services.AddSingleton<AttachmentStorageValidator>();
        services.AddHostedService(provider => provider.GetRequiredService<AttachmentStorageValidator>());
        services.AddHostedService<WebhookDispatcher>();
        services.AddHostedService<WebhookDeliveryWorker>();
        services.AddHostedService<ProvisioningConsumer>();
        services.AddHostedService<AuditRetentionWorker>();

        return services;
    }
}
