using ManufacturingWorks.SharedKernel;
namespace ManufacturingWorks.MasterData;

public sealed record Item
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public string ItemType { get; init; } = "";
    public string BaseUomCode { get; init; } = "";
    public Guid? CategoryId { get; init; }
    public bool LotTracked { get; init; }
    public bool SerialTracked { get; init; }
    public bool ExpiryRequired { get; init; }
    public int? ShelfLifeDays { get; init; }
    public bool IsActive { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record ItemCategory
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public Guid? ParentId { get; init; }
    public string DefaultTrackingPolicy { get; init; } = "none";
    public string DefaultReceiptStockStatus { get; init; } = "available";
    public bool IsActive { get; init; }
}

public sealed record Uom
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed record ItemUomConversion
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ItemId { get; init; }
    public string UomCode { get; init; } = "";
    public decimal Factor { get; init; }
    public int Version { get; init; }
}

public sealed record ItemBarcode
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ItemId { get; init; }
    public int Version { get; init; }
    public string Type { get; init; } = "";
    public string Value { get; init; } = "";
    public bool IsPrimary { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record ItemCompanySetting
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ItemId { get; init; }
    public Guid LegalEntityId { get; init; }
    public bool Purchasable { get; init; }
    public bool Sellable { get; init; }
    public bool StockManaged { get; init; }
    public string? DefaultTaxCode { get; init; }
    public string? PurchasingUomCode { get; init; }
    public string? PurchasingTaxCode { get; init; }
    public string? BuyerGroup { get; init; }
    public string? SalesUomCode { get; init; }
    public Guid? PriceListId { get; init; }
    public string? SalesTaxCode { get; init; }
    public Guid? DefaultWarehouseId { get; init; }
    public Guid? DefaultStorageLocationId { get; init; }
    public string? ReceiptStockStatus { get; init; }
    public decimal? BaseSalesPrice { get; init; }
    public decimal? BasePurchasePrice { get; init; }
    public decimal? SafetyStockQuantity { get; init; }
    public decimal? MinimumOrderQuantity { get; init; }
    public decimal? LotMultipleQuantity { get; init; }
    public int Version { get; init; }
}

public sealed record PriceList
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string CurrencyCode { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed record PriceListEntry
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PriceListId { get; init; }
    public int Version { get; init; }
    public Guid ItemId { get; init; }
    public string UomCode { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
    public bool IsActive { get; init; }
}

public sealed record PriceBreak
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PriceListEntryId { get; init; }
    public decimal MinimumQuantity { get; init; }
    public decimal UnitPrice { get; init; }
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record SupplierItemPrice
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Version { get; init; }
    public Guid SupplierId { get; init; }
    public Guid ItemId { get; init; }
    public string UomCode { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public string CurrencyCode { get; init; } = "";
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
    public bool IsActive { get; init; }
}

public sealed record Currency
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public int MinorUnits { get; init; }
    public bool IsActive { get; init; }
}

public sealed record ExchangeRate
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string FromCurrency { get; init; } = "";
    public string ToCurrency { get; init; } = "";
    public decimal Rate { get; init; }
    public DateOnly EffectiveFrom { get; init; }
}

public sealed record BusinessPartner
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string CountryCode { get; init; } = "";
    public bool IsCustomer { get; init; }
    public bool IsSupplier { get; init; }
    public bool IsActive { get; init; }
    public Guid? LegalEntityId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record BusinessPartnerBankAccount
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PartnerId { get; init; }
    public int Version { get; init; }
    public string BankName { get; init; } = "";
    public string AccountNumber { get; init; } = "";
    public string AccountHolderName { get; init; } = "";
    public string? Branch { get; init; }
    public string? SwiftCode { get; init; }
    public string? CurrencyCode { get; init; }
    public bool IsPrimary { get; init; }
    public bool IsActive { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record PartnerAddress
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public Guid PartnerId { get; init; }
    public string Role { get; init; } = "";
    public Guid LegalEntityId { get; init; }
    public string Line1 { get; init; } = "";
    public string? Line2 { get; init; }
    public string City { get; init; } = "";
    public string? PostalCode { get; init; }
    public string CountryCode { get; init; } = "";
    public bool IsDefault { get; init; }
    public bool IsActive { get; init; }
}

public sealed record PartnerContact
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public Guid PartnerId { get; init; }
    public string Name { get; init; } = "";
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public string? Role { get; init; }
    public bool IsActive { get; init; }
}

public sealed record CustomerProfile
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PartnerId { get; init; }
    public Guid LegalEntityId { get; init; }
    public decimal? CreditLimit { get; init; }
    public Guid? PaymentTermId { get; init; }
    public string? TaxCode { get; init; }
    public string? SalesCurrencyCode { get; init; }
    public Guid? PriceListId { get; init; }
    public string? CreditLimitReference { get; init; }
    public bool IsActive { get; init; }
    public int Version { get; init; }
}

public sealed record SupplierProfile
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid PartnerId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid? PaymentTermId { get; init; }
    public string? PurchasingCurrencyCode { get; init; }
    public Guid? TaxRegistrationId { get; init; }
    public bool IsActive { get; init; }
    public int Version { get; init; }
}

public sealed record PaymentTerm
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public int NetDays { get; init; }
    public int? DiscountDays { get; init; }
    public decimal? DiscountPercent { get; init; }
    public string DueDateRule { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed record TaxRegistration
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public Guid PartnerId { get; init; }
    public string CountryCode { get; init; } = "";
    public string TaxType { get; init; } = "";
    public string RegistrationNumber { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed record OutboxMessage : IOutboxMessage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public string CorrelationId { get; set; } = "";
    public DateTimeOffset? DispatchedAt { get; set; }
}
