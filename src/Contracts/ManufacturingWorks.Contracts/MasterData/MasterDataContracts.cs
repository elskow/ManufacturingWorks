using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Contracts.MasterData;

public sealed record TrackingPolicy(bool LotTracked, bool SerialTracked, bool ExpiryRequired)
{
    public static TrackingPolicy None { get; } = new(false, false, false);
}

public sealed record ItemSnapshot(
    Guid ItemId,
    string Code,
    string Name,
    string ItemType,
    string BaseUom,
    Guid? CategoryId,
    bool IsActive,
    TrackingPolicy Tracking,
    int? ShelfLifeDays = null);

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
    decimal? SafetyStockQuantity = null,
    decimal? MinimumOrderQuantity = null,
    decimal? LotMultipleQuantity = null);

public interface IItemCatalog
{
    Task<ItemSnapshot> Get(Guid tenantId, Guid itemId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ItemSnapshot>> GetMany(
        Guid tenantId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<string, ItemSnapshot>> GetByCodes(
        Guid tenantId,
        IReadOnlyCollection<string> codes,
        CancellationToken cancellationToken);

    Task<ItemCompanySettings> GetCompanySettings(
        Guid tenantId,
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ItemCompanySettings>> GetCompanySettingsMany(
        Guid tenantId,
        IReadOnlyCollection<Guid> itemIds,
        Guid legalEntityId,
        CancellationToken cancellationToken);
}

public interface IUomConverter
{
    Task<decimal> Convert(
        Guid tenantId,
        decimal value,
        string fromUom,
        string toUom,
        Guid? itemId,
        CancellationToken cancellationToken);
}

public static class QuantityConversion
{
    public static async Task<decimal> ToBaseAsync(
        Guid tenantId,
        IUomConverter? converter,
        ItemSnapshot item,
        decimal quantity,
        string? uom,
        string mismatchCode,
        CancellationToken cancellationToken)
    {
        var requested = string.IsNullOrWhiteSpace(uom) ? item.BaseUom : uom.Trim();

        if (string.Equals(requested, item.BaseUom, StringComparison.OrdinalIgnoreCase))
        {
            return Amounts.RoundQuantity(quantity);
        }

        if (converter is null)
        {
            throw new Rejection(
                mismatchCode,
                $"The quantity is expressed in {requested} but the item base unit is {item.BaseUom}.",
                new Dictionary<string, string> { ["uom"] = requested });
        }

        return Amounts.RoundQuantity(
            await converter.Convert(tenantId, quantity, requested, item.BaseUom, item.ItemId, cancellationToken));
    }
}

public sealed record BusinessPartnerSnapshot(
    Guid PartnerId,
    string Code,
    string Name,
    bool IsCustomer,
    bool IsSupplier,
    bool IsActive,
    Guid? LegalEntityId,
    string? CountryCode = null);

public interface IBusinessPartnerDirectory
{
    Task<BusinessPartnerSnapshot> Get(Guid tenantId, Guid partnerId, CancellationToken cancellationToken);

    Task<BusinessPartnerSnapshot?> Find(Guid tenantId, Guid partnerId, CancellationToken cancellationToken);
}

public sealed record CustomerCreditSettings(
    decimal? CreditLimit,
    string? PaymentTermCode,
    bool IsActive,
    string? TaxRegistration = null,
    string? TaxRegistrationType = null);

public interface ICustomerCreditSettings
{
    Task<CustomerCreditSettings?> Get(
        Guid tenantId,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken);
}

public interface ITaxRegistrationDirectory
{
    Task<string?> FindType(
        Guid tenantId,
        Guid partnerId,
        string registrationNumber,
        CancellationToken cancellationToken);
}

public sealed record PaymentTermSnapshot(Guid Id, string Code, int NetDays, string DueDateRule, bool IsActive)
{
    public DateOnly DueDate(DateOnly invoiceDate)
    {
        var shifted = invoiceDate.AddDays(NetDays);

        return string.Equals(DueDateRule, "end_of_month", StringComparison.OrdinalIgnoreCase)
            ? new DateOnly(shifted.Year, shifted.Month, DateTime.DaysInMonth(shifted.Year, shifted.Month))
            : shifted;
    }
}

public interface IPaymentTermsDirectory
{
    Task<PaymentTermSnapshot?> Find(Guid tenantId, string code, CancellationToken cancellationToken);
}

public sealed record PriceQuery(
    Guid TenantId,
    Guid LegalEntityId,
    Guid PartnerId,
    Guid ItemId,
    DateOnly Date,
    string? Uom,
    decimal? Quantity = null);

public sealed record ResolvedPrice(
    decimal UnitPrice,
    string CurrencyCode,
    string Source,
    Guid? ReferenceId,
    string? PriceListCode = null,
    decimal? PriceBreakMinimumQuantity = null);

public interface IPriceResolver
{
    Task<ResolvedPrice> ResolveSales(PriceQuery query, CancellationToken cancellationToken);

    Task<ResolvedPrice> ResolvePurchase(PriceQuery query, CancellationToken cancellationToken);
}

public interface IUomUsageReader
{
    Task<bool> HasActiveDocumentLinesAsync(
        Guid tenantId,
        string uomCode,
        CancellationToken cancellationToken);
}

public interface IBusinessPartnerUsageReader
{
    Task<bool> HasOpenOrActiveDocumentsAsync(
        Guid tenantId,
        Guid partnerId,
        CancellationToken cancellationToken);
}

public interface IExchangeRateReader
{
    Task<decimal?> GetRateAsync(
        Guid tenantId,
        string fromCurrency,
        string toCurrency,
        DateOnly onDate,
        CancellationToken cancellationToken);
}
