using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;
public sealed record Item(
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

public sealed record ItemCompanySettings(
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

public sealed record ItemRead(Item Item, ItemCompanySettings? Settings);

public sealed record ItemBarcode(Guid Id, int Version, Guid ItemId, string Type, string Value, bool IsPrimary, DateTimeOffset CreatedAt);

public sealed record ItemScanMatch(Item Item, string MatchedBy, string MatchedValue, string? BarcodeType, Guid? BarcodeId);

public sealed record Uom(Guid Id, int Version, string Code, string Name, bool IsActive);

public sealed record UomConversion(Guid Id, Guid ItemId, string FromUom, string ToUom, string Factor, int Version);

public sealed record ItemCategory(Guid Id, int Version, string Code, string Name, Guid? ParentCategoryId, string DefaultTrackingPolicy, string DefaultReceiptStockStatus, bool IsActive);

public sealed record QuantityValue(string Value, string Uom)
{
    public decimal Amount => decimal.Parse(Value, CultureInfo.InvariantCulture);
}

public sealed record MoneyValue(string Amount, string Currency)
{
    public decimal AmountValue => decimal.Parse(Amount, CultureInfo.InvariantCulture);
}

public sealed record BusinessPartner(Guid Id, string Code, string Name, string CountryCode, bool IsActive, bool HasCustomerProfile, bool HasSupplierProfile, int Version, bool IsCustomer, bool IsSupplier, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, Guid? LegalEntityId);

public sealed record CustomerProfile(Guid PartnerId, Guid LegalEntityId, decimal? CreditLimit, Guid? PaymentTermId, string? PaymentTermCode, string? TaxCode, string? SalesCurrencyCode, Guid? PriceListId, string? CreditLimitReference, bool IsActive, int Version, DateOnly? DueDatePreview);

public sealed record SupplierProfile(Guid PartnerId, Guid LegalEntityId, Guid? PaymentTermId, string? PaymentTermCode, string? PurchasingCurrencyCode, Guid? TaxRegistrationId, bool IsActive, int Version);

public sealed record PriceList(Guid Id, int Version, Guid LegalEntityId, string Code, string Name, string CurrencyCode, bool IsActive);

public sealed record PriceBreak(Guid Id, decimal MinimumQuantity, decimal UnitPrice, int Version);

public sealed record PriceListEntry(Guid Id, int Version, Guid PriceListId, Guid ItemId, string UomCode, decimal UnitPrice, DateOnly EffectiveFrom, DateOnly? EffectiveTo, bool IsActive, IReadOnlyList<PriceBreak> Breaks);

public sealed record SupplierItemPrice(Guid Id, int Version, Guid LegalEntityId, Guid SupplierId, Guid ItemId, string UomCode, decimal UnitPrice, string CurrencyCode, DateOnly EffectiveFrom, DateOnly? EffectiveTo, bool IsActive);

public sealed record BusinessPartnerBankAccount(Guid Id, int Version, Guid PartnerId, string BankName, string AccountNumber, string AccountHolderName, string? Branch, string? SwiftCode, string? CurrencyCode, bool IsPrimary, bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record PartnerAddress(Guid Id, string Role, Guid LegalEntityId, string Line1, string? Line2, string City, string? PostalCode, string CountryCode, bool IsDefault, bool IsDefaultBilling, bool IsDefaultShipping, int Version, bool IsActive);

public sealed record PartnerContact(Guid Id, string Name, string? Email, string? Phone, string? Role, int Version, bool IsActive);

public sealed record TaxRegistration(Guid Id, string CountryCode, string TaxType, string Number, int Version, bool IsActive);

public sealed record PaymentTerms(Guid Id, string Code, string Name, int NetDays, int? DiscountDays, decimal? DiscountPercent, string DueDateRule, bool IsActive, int Version);

public sealed record Currency(string Code, int MinorUnits, bool IsActive, int Version);

public sealed record ExchangeRate(Guid Id, string FromCurrency, string ToCurrency, string Rate, string EffectiveFrom, int Version);

