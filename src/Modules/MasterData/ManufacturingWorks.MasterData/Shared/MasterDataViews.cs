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
    int Version);

internal sealed record ItemReadResponse(ItemResponse Item, ItemCompanySettingsResponse? Settings);

internal sealed record ItemCategoryResponse(
    Guid Id,
    int Version,
    string Code,
    string Name,
    Guid? ParentCategoryId,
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

internal sealed record CurrencyResponse(string Code, int MinorUnits, bool IsActive);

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
    DateTimeOffset UpdatedAt);

internal sealed record BusinessPartnerPageResponse(
    IReadOnlyList<BusinessPartnerResponse> Items,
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
    bool IsDefaultShipping);

internal sealed record PartnerAddressPageResponse(
    IReadOnlyList<PartnerAddressResponse> Items,
    PageMetaView Page);

internal sealed record PartnerContactResponse(
    Guid Id,
    string Name,
    string? Email,
    string? Phone,
    string? Role);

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
    bool IsActive,
    int Version,
    DateOnly? DueDatePreview);

internal sealed record SupplierProfileResponse(
    Guid PartnerId,
    Guid LegalEntityId,
    Guid? PaymentTermId,
    string? PaymentTermCode,
    bool IsActive,
    int Version);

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

