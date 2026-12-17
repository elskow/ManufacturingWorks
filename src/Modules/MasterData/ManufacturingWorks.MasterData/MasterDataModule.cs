using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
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

        services.AddDbContextPool<MasterDataDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddHttpContextAccessor();
        services.AddScoped<IItemCatalog, ItemCatalog>();
        services.AddScoped<IUomConverter, UomConverter>();
        services.AddScoped<IBusinessPartnerDirectory, BusinessPartnerDirectory>();
        services.AddScoped<ICustomerCreditSettings, CustomerCreditSettingsReader>();
        services.AddOutboxFeed<MasterDataDbContext, OutboxMessage>("MasterData");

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

        group.MapGet("/business-partners", BusinessPartnersListEndpoint.Handle);
        group.MapPost("/business-partners", BusinessPartnersCreateEndpoint.Handle);
        group.MapGet("/business-partners/{partnerId:guid}", BusinessPartnersGetEndpoint.Handle);
        group.MapPatch("/business-partners/{partnerId:guid}", BusinessPartnersPatchEndpoint.Handle);

        group.MapGet("/business-partners/{partnerId:guid}/customer-profile", CustomerProfileGetEndpoint.Handle);
        group.MapPut("/business-partners/{partnerId:guid}/customer-profile", CustomerProfilePutEndpoint.Handle);
        group.MapGet("/business-partners/{partnerId:guid}/supplier-profile", SupplierProfileGetEndpoint.Handle);
        group.MapPut("/business-partners/{partnerId:guid}/supplier-profile", SupplierProfilePutEndpoint.Handle);

        group.MapGet("/business-partners/{partnerId:guid}/addresses", PartnerAddressesListEndpoint.Handle);
        group.MapPost("/business-partners/{partnerId:guid}/addresses", PartnerAddressesCreateEndpoint.Handle);

        group.MapGet("/business-partners/{partnerId:guid}/contacts", PartnerContactsListEndpoint.Handle);
        group.MapPost("/business-partners/{partnerId:guid}/contacts", PartnerContactsCreateEndpoint.Handle);

        group.MapGet("/business-partners/{partnerId:guid}/tax-registrations", TaxRegistrationsListEndpoint.Handle);
        group.MapPost("/business-partners/{partnerId:guid}/tax-registrations", TaxRegistrationsCreateEndpoint.Handle);

        group.MapGet("/payment-terms", PaymentTermsListEndpoint.Handle);
        group.MapPost("/payment-terms", PaymentTermsCreateEndpoint.Handle);

        return app;
    }
}
