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
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ItemCompanySettings(Guid ItemId, Guid LegalEntityId, bool Purchasable, bool Sellable, bool StockManaged, string? DefaultTaxCode, int Version);

public sealed record ItemRead(Item Item, ItemCompanySettings? Settings);

public sealed record Uom(Guid Id, int Version, string Code, string Name, bool IsActive);

public sealed record UomConversion(Guid Id, Guid ItemId, string FromUom, string ToUom, string Factor, int Version);

public sealed record ItemCategory(Guid Id, int Version, string Code, string Name, Guid? ParentCategoryId, bool IsActive);

public sealed record QuantityValue(string Value, string Uom)
{
    public decimal Amount => decimal.Parse(Value, CultureInfo.InvariantCulture);
}

public sealed record MoneyValue(string Amount, string Currency)
{
    public decimal AmountValue => decimal.Parse(Amount, CultureInfo.InvariantCulture);
}

public sealed record BusinessPartner(Guid Id, string Code, string Name, string CountryCode, bool IsActive, bool HasCustomerProfile, bool HasSupplierProfile, int Version, bool IsCustomer, bool IsSupplier);

public sealed record CustomerProfile(Guid PartnerId, Guid LegalEntityId, decimal? CreditLimit, Guid? PaymentTermId, string? PaymentTermCode, string? TaxCode, bool IsActive, int Version, DateOnly? DueDatePreview);

public sealed record SupplierProfile(Guid PartnerId, Guid LegalEntityId, Guid? PaymentTermId, string? PaymentTermCode, bool IsActive, int Version);

public sealed record PartnerAddress(Guid Id, string Role, Guid LegalEntityId, string Line1, string? Line2, string City, string? PostalCode, string CountryCode, bool IsDefault, bool IsDefaultBilling, bool IsDefaultShipping);

public sealed record PartnerContact(Guid Id, string Name, string? Email, string? Phone, string? Role);

public sealed record TaxRegistration(Guid Id, string CountryCode, string TaxType, string Number);

public sealed record PaymentTerms(Guid Id, string Code, string Name, int NetDays, int? DiscountDays, decimal? DiscountPercent, string DueDateRule, bool IsActive);

