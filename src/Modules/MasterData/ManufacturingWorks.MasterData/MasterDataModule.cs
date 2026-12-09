using ManufacturingWorks.Contracts.MasterData;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.MasterData;

public static class MasterDataModule
{
    public static IServiceCollection AddMasterDataModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("MasterData")
            ?? configuration.GetConnectionString("Platform");

        services.AddDbContext<MasterDataDbContext>(options => options.UseNpgsql(connectionString));
        services.AddHttpContextAccessor();
        services.AddScoped<IItemCatalog, ItemCatalog>();
        services.AddScoped<IUomConverter, UomConverter>();

        return services;
    }

    public static IEndpointRouteBuilder MapMasterDataModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/items", ItemsListEndpoint.Handle);
        group.MapPost("/items", ItemsCreateEndpoint.Handle);
        group.MapGet("/items/{itemId:guid}", ItemsGetEndpoint.Handle);
        group.MapPatch("/items/{itemId:guid}", ItemsPatchEndpoint.Handle);
        group.MapPost("/items/{itemId:guid}/deactivate", ItemsDeactivateEndpoint.Handle);
        group.MapPut("/items/{itemId:guid}/tracking-policy", ItemsTrackingPolicyEndpoint.Handle);
        group.MapPost("/items/{itemId:guid}/tracking-policy", ItemsTrackingPolicyEndpoint.Handle);

        group.MapGet("/items/{itemId:guid}/company-settings", ItemCompanySettingsGetEndpoint.Handle);
        group.MapPut("/items/{itemId:guid}/company-settings", ItemCompanySettingsPutEndpoint.Handle);
        group.MapGet("/items/{itemId:guid}/company-settings/{legalEntityId:guid}", ItemCompanySettingsGetByLegalEntityEndpoint.Handle);
        group.MapPut("/items/{itemId:guid}/company-settings/{legalEntityId:guid}", ItemCompanySettingsPutByLegalEntityEndpoint.Handle);

        group.MapGet("/item-categories", ItemCategoriesListEndpoint.Handle);
        group.MapPost("/item-categories", ItemCategoriesCreateEndpoint.Handle);

        group.MapGet("/uoms", UomsListEndpoint.Handle);
        group.MapPost("/uoms", UomsCreateEndpoint.Handle);
        group.MapGet("/uoms/{uomCode}/conversions", UomConversionsListEndpoint.Handle);
        group.MapPost("/uoms/{uomCode}/conversions", UomConversionsCreateEndpoint.Handle);
        group.MapPut("/uoms/{uomCode}/conversions", UomConversionsPutEndpoint.Handle);
        group.MapDelete("/uoms/{uomCode}/conversions", UomConversionsDeleteEndpoint.Handle);

        group.MapGet("/currencies", CurrenciesListEndpoint.Handle);

        return app;
    }
}
