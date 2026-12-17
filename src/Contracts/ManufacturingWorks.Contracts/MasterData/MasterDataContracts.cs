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
    TrackingPolicy Tracking);

public sealed record ItemCompanySettings(
    Guid ItemId,
    Guid LegalEntityId,
    bool Purchasable,
    bool Sellable,
    bool StockManaged,
    string? DefaultTaxCode);

public interface IItemCatalog
{
    Task<ItemSnapshot> Get(Guid itemId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ItemSnapshot>> GetMany(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken);

    Task<ItemCompanySettings> GetCompanySettings(
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ItemCompanySettings>> GetCompanySettingsMany(
        IReadOnlyCollection<Guid> itemIds,
        Guid legalEntityId,
        CancellationToken cancellationToken);
}

public interface IUomConverter
{
    Task<decimal> Convert(
        decimal value,
        string fromUom,
        string toUom,
        Guid? itemId,
        CancellationToken cancellationToken);
}

public static class QuantityConversion
{
    public static async Task<decimal> ToBaseAsync(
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
            await converter.Convert(quantity, requested, item.BaseUom, item.ItemId, cancellationToken));
    }
}

public sealed record BusinessPartnerSnapshot(
    Guid PartnerId,
    string Code,
    string Name,
    bool IsCustomer,
    bool IsSupplier,
    bool IsActive);

public interface IBusinessPartnerDirectory
{
    Task<BusinessPartnerSnapshot> Get(Guid partnerId, CancellationToken cancellationToken);
}

public sealed record CustomerCreditSettings(decimal? CreditLimit, string? PaymentTermCode, bool IsActive);

public interface ICustomerCreditSettings
{
    Task<CustomerCreditSettings?> Get(Guid customerId, Guid legalEntityId, CancellationToken cancellationToken);
}
