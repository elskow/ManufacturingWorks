using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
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

        services.AddDataProtection();
        services.AddDbContextPool<MasterDataDbContext>(options => options.UseNpgsql(connectionString), poolSize: 64);
        services.AddHttpContextAccessor();
        services.AddScoped<IItemCatalog, ItemCatalog>();
        services.AddScoped<IUomConverter, UomConverter>();
        services.AddScoped<IBusinessPartnerDirectory, BusinessPartnerDirectory>();
        services.AddScoped<ICustomerCreditSettings, CustomerCreditSettingsReader>();
        services.AddScoped<IPaymentTermsDirectory, PaymentTermDirectory>();
        services.AddScoped<IPriceResolver, PriceResolver>();
        services.AddScoped<IExchangeRateReader, ExchangeRateReader>();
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
        group.MapPatch("/item-categories/{categoryId:guid}", ItemCategoriesUpdateEndpoint.Handle);
        group.MapPost("/item-categories/{categoryId:guid}/deactivate", ItemCategoriesDeactivateEndpoint.Handle);

        group.MapGet("/price-lists", PriceListsListEndpoint.Handle);
        group.MapPost("/price-lists", PriceListsCreateEndpoint.Handle);
        group.MapPatch("/price-lists/{priceListId:guid}/deactivate", PriceListsDeactivateEndpoint.Handle);
        group.MapGet("/price-lists/{priceListId:guid}/entries", PriceListEntriesListEndpoint.Handle);
        group.MapPost("/price-lists/{priceListId:guid}/entries", PriceListEntriesCreateEndpoint.Handle);
        group.MapPatch("/price-lists/{priceListId:guid}/entries/{entryId:guid}/deactivate", PriceListEntriesDeactivateEndpoint.Handle);

        group.MapGet("/supplier-item-prices", SupplierItemPricesListEndpoint.Handle);
        group.MapPost("/supplier-item-prices", SupplierItemPricesCreateEndpoint.Handle);
        group.MapPatch("/supplier-item-prices/{supplierItemPriceId:guid}/deactivate", SupplierItemPricesDeactivateEndpoint.Handle);

        group.MapGet("/uoms", UomsListEndpoint.Handle);
        group.MapPost("/uoms", UomsCreateEndpoint.Handle);
        group.MapGet("/uoms/{uomCode}/conversions", UomConversionsListEndpoint.Handle);
        group.MapPost("/uoms/{uomCode}/conversions", UomConversionsCreateEndpoint.Handle);
        group.MapPut("/uoms/{uomCode}/conversions", UomConversionsPutEndpoint.Handle);
        group.MapDelete("/uoms/{uomCode}/conversions", UomConversionsDeleteEndpoint.Handle);

        group.MapPost("/currencies", CurrenciesCreateEndpoint.Handle);
        group.MapGet("/currencies", CurrenciesListEndpoint.Handle);
        group.MapPatch("/currencies/{code}", CurrenciesUpdateEndpoint.Handle);
        group.MapPost("/currencies/{code}/deactivate", CurrenciesDeactivateEndpoint.Handle);
        group.MapPost("/exchange-rates", ExchangeRatesCreateEndpoint.Handle);
        group.MapGet("/exchange-rates", ExchangeRatesListEndpoint.Handle);
        group.MapPatch("/exchange-rates/{id:guid}", ExchangeRatesUpdateEndpoint.Handle);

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
        group.MapPatch("/business-partners/{partnerId:guid}/addresses/{addressId:guid}", PartnerAddressesUpdateEndpoint.Handle);
        group.MapPost("/business-partners/{partnerId:guid}/addresses/{addressId:guid}/deactivate", PartnerAddressesDeactivateEndpoint.Handle);

        group.MapGet("/business-partners/{partnerId:guid}/contacts", PartnerContactsListEndpoint.Handle);
        group.MapPost("/business-partners/{partnerId:guid}/contacts", PartnerContactsCreateEndpoint.Handle);
        group.MapPatch("/business-partners/{partnerId:guid}/contacts/{contactId:guid}", PartnerContactsUpdateEndpoint.Handle);
        group.MapPost("/business-partners/{partnerId:guid}/contacts/{contactId:guid}/deactivate", PartnerContactsDeactivateEndpoint.Handle);

        group.MapGet("/business-partners/{partnerId:guid}/tax-registrations", TaxRegistrationsListEndpoint.Handle);
        group.MapPost("/business-partners/{partnerId:guid}/tax-registrations", TaxRegistrationsCreateEndpoint.Handle);
        group.MapPatch("/business-partners/{partnerId:guid}/tax-registrations/{registrationId:guid}", TaxRegistrationsUpdateEndpoint.Handle);
        group.MapPost("/business-partners/{partnerId:guid}/tax-registrations/{registrationId:guid}/deactivate", TaxRegistrationsDeactivateEndpoint.Handle);

        group.MapGet("/payment-terms", PaymentTermsListEndpoint.Handle);
        group.MapPost("/payment-terms", PaymentTermsCreateEndpoint.Handle);
        group.MapPatch("/payment-terms/{paymentTermId:guid}", PaymentTermsUpdateEndpoint.Handle);
        group.MapPost("/payment-terms/{paymentTermId:guid}/deactivate", PaymentTermsDeactivateEndpoint.Handle);

        return app;
    }
}
