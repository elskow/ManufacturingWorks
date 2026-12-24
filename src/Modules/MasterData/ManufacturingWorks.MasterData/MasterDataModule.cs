using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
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
        services.AddScoped<IItemCatalog, ItemCatalog>();
        services.AddScoped<IUomConverter, UomConverter>();
        services.AddScoped<IBusinessPartnerDirectory, BusinessPartnerDirectory>();
        services.AddScoped<ICustomerCreditSettings, CustomerCreditSettingsReader>();
        services.AddScoped<ITaxRegistrationDirectory, TaxRegistrationDirectory>();
        services.AddScoped<IPaymentTermsDirectory, PaymentTermDirectory>();
        services.AddScoped<IPriceResolver, PriceResolver>();
        services.AddScoped<IExchangeRateReader, ExchangeRateReader>();
        services.AddScoped<ITaxCodeUsageReader, MasterDataTaxCodeUsageReader>();
        services.AddScoped<IBulkImportHandler, UomImportHandler>();
        services.AddScoped<IBulkImportHandler, ItemImportHandler>();
        services.AddScoped<IBulkImportHandler, PartnerImportHandler>();
        services.AddScoped<IBulkImportHandler, PriceListImportHandler>();
        services.AddScoped<IBulkImportHandler, PriceListEntryImportHandler>();
        services.AddScoped<ITenantExportContributor, MasterDataTenantExportContributor>();
        services.AddOutboxFeed<MasterDataDbContext, OutboxMessage>("MasterData");

        return services;
    }

    public static IEndpointRouteBuilder MapMasterDataModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapGet("/items", ItemsListEndpoint.Handle)
            .Produces<ItemPageResponse>()
            .WithPaging();
        group.MapPost("/items", ItemsCreateEndpoint.Handle)
            .Produces<ItemResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/items/{itemId:guid}", ItemsGetEndpoint.Handle)
            .Produces<ItemReadResponse>()
            .WithETag();
        group.MapPatch("/items/{itemId:guid}", ItemsPatchEndpoint.Handle)
            .Produces<ItemResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/items/{itemId:guid}/deactivate", ItemsDeactivateEndpoint.Handle)
            .Produces<ItemResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/items/{itemId:guid}/tracking-policy", ItemsTrackingPolicyEndpoint.Handle)
            .Produces<ItemResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/items/{itemId:guid}/barcodes", ItemBarcodesEndpoints.List)
            .Produces<List<ItemBarcodeView>>();
        group.MapPost("/items/{itemId:guid}/barcodes", ItemBarcodesEndpoints.Create)
            .Produces<ItemBarcodeView>(StatusCodes.Status201Created);
        group.MapDelete("/items/{itemId:guid}/barcodes/{barcodeId:guid}", ItemBarcodesEndpoints.Delete)
            .Produces(StatusCodes.Status204NoContent);
        group.MapGet("/item-scan", ItemBarcodesEndpoints.Scan)
            .Produces<ItemScanResponse>()
            .WithQueryParameter("code", required: true);

        group.MapGet("/items/{itemId:guid}/company-settings", ItemCompanySettingsGetEndpoint.Handle)
            .Produces<ItemReadResponse>()
            .WithETag();
        group.MapPut("/items/{itemId:guid}/company-settings", ItemCompanySettingsPutEndpoint.Handle)
            .Produces<ItemCompanySettingsResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/items/{itemId:guid}/company-settings/{legalEntityId:guid}", ItemCompanySettingsGetByLegalEntityEndpoint.Handle)
            .Produces<ItemCompanySettingsResponse>()
            .WithETag();
        group.MapPut("/items/{itemId:guid}/company-settings/{legalEntityId:guid}", ItemCompanySettingsPutByLegalEntityEndpoint.Handle)
            .Produces<ItemCompanySettingsResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/item-categories", ItemCategoriesListEndpoint.Handle)
            .Produces<ItemCategoryPageResponse>()
            .WithPaging();
        group.MapPost("/item-categories", ItemCategoriesCreateEndpoint.Handle)
            .Produces<ItemCategoryResponse>(StatusCodes.Status201Created);
        group.MapPatch("/item-categories/{categoryId:guid}", ItemCategoriesUpdateEndpoint.Handle)
            .Produces<ItemCategoryResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/item-categories/{categoryId:guid}/deactivate", ItemCategoriesDeactivateEndpoint.Handle)
            .Produces<ItemCategoryResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/price-lists", PriceListsListEndpoint.Handle)
            .Produces<PriceListPageResponse>()
            .WithPaging();
        group.MapPost("/price-lists", PriceListsCreateEndpoint.Handle)
            .Produces<PriceListResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/price-lists/{priceListId:guid}/deactivate", PriceListsDeactivateEndpoint.Handle)
            .Produces<PriceListResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/price-lists/{priceListId:guid}/entries", PriceListEntriesListEndpoint.Handle)
            .Produces<PriceListEntryPageResponse>()
            .WithPaging();
        group.MapPost("/price-lists/{priceListId:guid}/entries", PriceListEntriesCreateEndpoint.Handle)
            .Produces<PriceListEntryResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/price-lists/{priceListId:guid}/entries/{entryId:guid}", PriceListEntriesUpdateEndpoint.Handle)
            .Produces<PriceListEntryResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPut("/price-lists/{priceListId:guid}/entries/{entryId:guid}", PriceListEntriesUpdateEndpoint.Handle)
            .Produces<PriceListEntryResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPatch("/price-lists/{priceListId:guid}/entries/{entryId:guid}/deactivate", PriceListEntriesDeactivateEndpoint.Handle)
            .Produces<PriceListEntryResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/supplier-item-prices", SupplierItemPricesListEndpoint.Handle)
            .Produces<SupplierItemPricePageResponse>()
            .WithPaging();
        group.MapPost("/supplier-item-prices", SupplierItemPricesCreateEndpoint.Handle)
            .Produces<SupplierItemPriceResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/supplier-item-prices/{supplierItemPriceId:guid}", SupplierItemPricesUpdateEndpoint.Handle)
            .Produces<SupplierItemPriceResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPut("/supplier-item-prices/{supplierItemPriceId:guid}", SupplierItemPricesUpdateEndpoint.Handle)
            .Produces<SupplierItemPriceResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPatch("/supplier-item-prices/{supplierItemPriceId:guid}/deactivate", SupplierItemPricesDeactivateEndpoint.Handle)
            .Produces<SupplierItemPriceResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/uoms", UomsListEndpoint.Handle)
            .Produces<UomPageResponse>()
            .WithPaging();
        group.MapPost("/uoms", UomsCreateEndpoint.Handle)
            .Produces<UomResponse>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapPatch("/uoms/{uomCode}", UomsUpdateEndpoint.Handle)
            .Produces<UomResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/uoms/{uomCode}/deactivate", UomsDeactivateEndpoint.Handle)
            .Produces<UomResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/uoms/{uomCode}/reactivate", UomsReactivateEndpoint.Handle)
            .Produces<UomResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/uoms/{uomCode}/conversions", UomConversionsListEndpoint.Handle)
            .Produces<UomConversionPageResponse>()
            .WithPaging();
        group.MapPost("/uoms/{uomCode}/conversions", UomConversionsCreateEndpoint.Handle)
            .Produces<UomConversionResponse>(StatusCodes.Status201Created)
            .WithETag(StatusCodes.Status201Created);
        group.MapPut("/uoms/{uomCode}/conversions", UomConversionsPutEndpoint.Handle)
            .Produces<UomConversionResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapDelete("/uoms/{uomCode}/conversions", UomConversionsDeleteEndpoint.Handle)
            .Produces(StatusCodes.Status204NoContent)
            .WithIfMatch();

        group.MapPost("/currencies", CurrenciesCreateEndpoint.Handle)
            .Produces<CurrencyResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/currencies", CurrenciesListEndpoint.Handle)
            .Produces<CurrencyPageResponse>()
            .WithPaging();
        group.MapPatch("/currencies/{code}", CurrenciesUpdateEndpoint.Handle)
            .Produces<CurrencyResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/currencies/{code}/deactivate", CurrenciesDeactivateEndpoint.Handle)
            .Produces<CurrencyResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/exchange-rates", ExchangeRatesCreateEndpoint.Handle)
            .Produces<ExchangeRateResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/exchange-rates", ExchangeRatesListEndpoint.Handle)
            .Produces<PageView<ExchangeRateResponse>>()
            .WithPaging()
            .WithQueryParameter("fromCurrency")
            .WithQueryParameter("toCurrency");
        group.MapPatch("/exchange-rates/{id:guid}", ExchangeRatesUpdateEndpoint.Handle)
            .Produces<ExchangeRateResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/business-partners", BusinessPartnersListEndpoint.Handle)
            .Produces<BusinessPartnerPageResponse>()
            .WithPaging();
        group.MapPost("/business-partners", BusinessPartnersCreateEndpoint.Handle)
            .Produces<BusinessPartnerResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/business-partners/{partnerId:guid}", BusinessPartnersGetEndpoint.Handle)
            .Produces<BusinessPartnerResponse>()
            .WithETag();
        group.MapPatch("/business-partners/{partnerId:guid}", BusinessPartnersPatchEndpoint.Handle)
            .Produces<BusinessPartnerResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/business-partners/{partnerId:guid}/customer-profile", CustomerProfileGetEndpoint.Handle)
            .Produces<CustomerProfileResponse>()
            .WithETag();
        group.MapPut("/business-partners/{partnerId:guid}/customer-profile", CustomerProfilePutEndpoint.Handle)
            .Produces<CustomerProfileResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapGet("/business-partners/{partnerId:guid}/supplier-profile", SupplierProfileGetEndpoint.Handle)
            .Produces<SupplierProfileResponse>()
            .WithETag();
        group.MapPut("/business-partners/{partnerId:guid}/supplier-profile", SupplierProfilePutEndpoint.Handle)
            .Produces<SupplierProfileResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/business-partners/{partnerId:guid}/addresses", PartnerAddressesListEndpoint.Handle)
            .Produces<PartnerAddressPageResponse>()
            .WithPaging();
        group.MapPost("/business-partners/{partnerId:guid}/addresses", PartnerAddressesCreateEndpoint.Handle)
            .Produces<PartnerAddressResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/business-partners/{partnerId:guid}/addresses/{addressId:guid}", PartnerAddressesUpdateEndpoint.Handle)
            .Produces<PartnerAddressResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/business-partners/{partnerId:guid}/addresses/{addressId:guid}/deactivate", PartnerAddressesDeactivateEndpoint.Handle)
            .Produces<PartnerAddressResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/business-partners/{partnerId:guid}/contacts", PartnerContactsListEndpoint.Handle)
            .Produces<PartnerContactPageResponse>()
            .WithPaging();
        group.MapPost("/business-partners/{partnerId:guid}/contacts", PartnerContactsCreateEndpoint.Handle)
            .Produces<PartnerContactResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/business-partners/{partnerId:guid}/contacts/{contactId:guid}", PartnerContactsUpdateEndpoint.Handle)
            .Produces<PartnerContactResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/business-partners/{partnerId:guid}/contacts/{contactId:guid}/deactivate", PartnerContactsDeactivateEndpoint.Handle)
            .Produces<PartnerContactResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/business-partners/{partnerId:guid}/bank-accounts", BusinessPartnerBankAccountsListEndpoint.Handle)
            .Produces<BusinessPartnerBankAccountPageResponse>()
            .WithPaging();
        group.MapPost("/business-partners/{partnerId:guid}/bank-accounts", BusinessPartnerBankAccountsCreateEndpoint.Handle)
            .Produces<BusinessPartnerBankAccountResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapGet("/business-partners/{partnerId:guid}/bank-accounts/{bankAccountId:guid}", BusinessPartnerBankAccountsGetEndpoint.Handle)
            .Produces<BusinessPartnerBankAccountResponse>()
            .WithETag();
        group.MapPatch("/business-partners/{partnerId:guid}/bank-accounts/{bankAccountId:guid}", BusinessPartnerBankAccountsPatchEndpoint.Handle)
            .Produces<BusinessPartnerBankAccountResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapDelete("/business-partners/{partnerId:guid}/bank-accounts/{bankAccountId:guid}", BusinessPartnerBankAccountsDeleteEndpoint.Handle)
            .Produces(StatusCodes.Status204NoContent)
            .WithIfMatch();

        group.MapGet("/business-partners/{partnerId:guid}/tax-registrations", TaxRegistrationsListEndpoint.Handle)
            .Produces<TaxRegistrationPageResponse>()
            .WithPaging();
        group.MapPost("/business-partners/{partnerId:guid}/tax-registrations", TaxRegistrationsCreateEndpoint.Handle)
            .Produces<TaxRegistrationResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/business-partners/{partnerId:guid}/tax-registrations/{registrationId:guid}", TaxRegistrationsUpdateEndpoint.Handle)
            .Produces<TaxRegistrationResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/business-partners/{partnerId:guid}/tax-registrations/{registrationId:guid}/deactivate", TaxRegistrationsDeactivateEndpoint.Handle)
            .Produces<TaxRegistrationResponse>()
            .WithIfMatch()
            .WithETag();

        group.MapGet("/payment-terms", PaymentTermsListEndpoint.Handle)
            .Produces<PaymentTermPageResponse>()
            .WithPaging();
        group.MapPost("/payment-terms", PaymentTermsCreateEndpoint.Handle)
            .Produces<PaymentTermResponse>(StatusCodes.Status201Created)
            .WithETag();
        group.MapPatch("/payment-terms/{paymentTermId:guid}", PaymentTermsUpdateEndpoint.Handle)
            .Produces<PaymentTermResponse>()
            .WithIfMatch()
            .WithETag();
        group.MapPost("/payment-terms/{paymentTermId:guid}/deactivate", PaymentTermsDeactivateEndpoint.Handle)
            .Produces<PaymentTermResponse>()
            .WithIfMatch()
            .WithETag();

        return app;
    }
}
