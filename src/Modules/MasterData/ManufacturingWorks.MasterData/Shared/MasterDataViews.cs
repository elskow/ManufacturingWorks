using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal sealed record TrackingPayload(bool Lot, bool Serial, bool Expiry);

internal sealed record ItemResponse(
    Guid Id,
    int Version,
    string Code,
    string Name,
    string? Description,
    string ItemType,
    string BaseUom,
    Guid? CategoryId,
    string TrackingPolicy,
    bool ExpiryRequired,
    int? ShelfLifeDays,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record ItemPageResponse(IReadOnlyList<ItemResponse> Items, PageMetaView Page);

internal sealed record ItemCompanySettingsResponse(
    Guid ItemId,
    Guid LegalEntityId,
    bool Purchasable,
    bool Sellable,
    bool StockManaged,
    string? DefaultTaxCode,
    string? PurchasingUomCode,
    string? PurchasingTaxCode,
    string? BuyerGroup,
    string? SalesUomCode,
    Guid? PriceListId,
    string? SalesTaxCode,
    Guid? DefaultWarehouseId,
    Guid? DefaultStorageLocationId,
    string? ReceiptStockStatus,
    decimal? BaseSalesPrice,
    decimal? BasePurchasePrice,
    decimal? SafetyStockQuantity,
    decimal? MinimumOrderQuantity,
    decimal? LotMultipleQuantity,
    int Version);

internal sealed record ItemReadResponse(ItemResponse Item, ItemCompanySettingsResponse? Settings);

internal sealed record ItemCategoryResponse(
    Guid Id,
    int Version,
    string Code,
    string Name,
    Guid? ParentCategoryId,
    string DefaultTrackingPolicy,
    string DefaultReceiptStockStatus,
    bool IsActive);

internal sealed record ItemCategoryPageResponse(IReadOnlyList<ItemCategoryResponse> Items, PageMetaView Page);

internal sealed record UomResponse(Guid Id, int Version, string Code, string Name, bool IsActive);

internal sealed record UomPageResponse(IReadOnlyList<UomResponse> Items, PageMetaView Page);

internal sealed record UomConversionResponse(
    Guid Id,
    Guid ItemId,
    string FromUom,
    string ToUom,
    string Factor,
    int Version);

internal sealed record UomConversionPageResponse(IReadOnlyList<UomConversionResponse> Items, PageMetaView Page);

internal sealed record CurrencyResponse(string Code, int MinorUnits, bool IsActive, int Version);

internal sealed record CurrencyPageResponse(IReadOnlyList<CurrencyResponse> Items, PageMetaView Page);

internal sealed record BusinessPartnerResponse(
    Guid Id,
    int Version,
    string Code,
    string Name,
    string CountryCode,
    bool IsActive,
    bool IsCustomer,
    bool IsSupplier,
    bool HasCustomerProfile,
    bool HasSupplierProfile,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    Guid? LegalEntityId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<BusinessPartnerBankAccountResponse>? BankAccounts = null);

internal sealed record BusinessPartnerPageResponse(
    IReadOnlyList<BusinessPartnerResponse> Items,
    PageMetaView Page);

internal sealed record BusinessPartnerBankAccountResponse(
    Guid Id,
    int Version,
    Guid PartnerId,
    string BankName,
    string AccountNumber,
    string AccountHolderName,
    string? Branch,
    string? SwiftCode,
    string? CurrencyCode,
    bool IsPrimary,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record BusinessPartnerBankAccountPageResponse(
    IReadOnlyList<BusinessPartnerBankAccountResponse> Items,
    PageMetaView Page);

internal sealed record PartnerAddressResponse(
    Guid Id,
    int Version,
    string Role,
    Guid LegalEntityId,
    string Line1,
    string? Line2,
    string City,
    string? PostalCode,
    string CountryCode,
    bool IsDefault,
    bool IsDefaultBilling,
    bool IsDefaultShipping,
    bool IsActive);

internal sealed record PartnerAddressPageResponse(
    IReadOnlyList<PartnerAddressResponse> Items,
    PageMetaView Page);

internal sealed record PartnerContactResponse(
    Guid Id,
    int Version,
    string Name,
    string? Email,
    string? Phone,
    string? Role,
    bool IsActive);

internal sealed record PartnerContactPageResponse(
    IReadOnlyList<PartnerContactResponse> Items,
    PageMetaView Page);

internal sealed record CustomerProfileResponse(
    Guid PartnerId,
    Guid LegalEntityId,
    decimal? CreditLimit,
    Guid? PaymentTermId,
    string? PaymentTermCode,
    string? TaxCode,
    string? SalesCurrencyCode,
    Guid? PriceListId,
    string? CreditLimitReference,
    bool IsActive,
    int Version,
    DateOnly? DueDatePreview);

internal sealed record SupplierProfileResponse(
    Guid PartnerId,
    Guid LegalEntityId,
    Guid? PaymentTermId,
    string? PaymentTermCode,
    string? PurchasingCurrencyCode,
    Guid? TaxRegistrationId,
    bool IsActive,
    int Version);

internal sealed record PriceListResponse(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    string Code,
    string Name,
    string CurrencyCode,
    bool IsActive);

internal sealed record PriceListPageResponse(
    IReadOnlyList<PriceListResponse> Items,
    PageMetaView Page);

internal sealed record PriceBreakResponse(
    Guid Id,
    decimal MinimumQuantity,
    decimal UnitPrice,
    int Version);

internal sealed record PriceListEntryResponse(
    Guid Id,
    int Version,
    Guid PriceListId,
    Guid ItemId,
    string UomCode,
    decimal UnitPrice,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    bool IsActive,
    IReadOnlyList<PriceBreakResponse> Breaks);

internal sealed record PriceListEntryPageResponse(
    IReadOnlyList<PriceListEntryResponse> Items,
    PageMetaView Page);

internal sealed record SupplierItemPriceResponse(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    Guid SupplierId,
    Guid ItemId,
    string UomCode,
    decimal UnitPrice,
    string CurrencyCode,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    bool IsActive);

internal sealed record SupplierItemPricePageResponse(
    IReadOnlyList<SupplierItemPriceResponse> Items,
    PageMetaView Page);

internal sealed record TaxRegistrationResponse(
    Guid Id,
    int Version,
    string CountryCode,
    string TaxType,
    string Number,
    bool IsActive);

internal sealed record TaxRegistrationPageResponse(
    IReadOnlyList<TaxRegistrationResponse> Items,
    PageMetaView Page);

internal sealed record PaymentTermResponse(
    Guid Id,
    int Version,
    string Code,
    string Name,
    int NetDays,
    int? DiscountDays,
    decimal? DiscountPercent,
    string DueDateRule,
    bool IsActive);

internal sealed record PaymentTermPageResponse(
    IReadOnlyList<PaymentTermResponse> Items,
    PageMetaView Page);

