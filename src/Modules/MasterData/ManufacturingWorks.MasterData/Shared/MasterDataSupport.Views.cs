using System.Text.Json;

namespace ManufacturingWorks.MasterData;

internal static partial class MasterDataSupport
{
    private static readonly JsonSerializerOptions EventSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal static ItemResponse View(Item item) => new(
        item.Id,
        item.Version,
        item.Code,
        item.Name,
        item.Description,
        item.ItemType,
        item.BaseUomCode,
        item.CategoryId,
        TrackingPolicyFor(item),
        item.ExpiryRequired,
        item.ShelfLifeDays,
        item.IsActive,
        item.CreatedAt,
        item.UpdatedAt);

    internal static string TrackingPolicyFor(Item item) =>
        item.LotTracked ? TrackingPolicies.Lot
        : item.SerialTracked ? TrackingPolicies.Serial
        : TrackingPolicies.None;

    internal static ItemSnapshotPayload Snapshot(Item item) => new(
        item.Id,
        item.Code,
        item.Name,
        item.Description,
        item.ItemType,
        item.BaseUomCode,
        new TrackingPayload(item.LotTracked, item.SerialTracked, item.ExpiryRequired),
        item.ShelfLifeDays,
        item.IsActive);

    internal static ItemEventPayload ItemEvent(Guid eventId, Guid tenantId, Item item, Item? before = null) => new(
        eventId,
        tenantId,
        item.Id,
        item.Code,
        item.Name,
        item.Description,
        item.ItemType,
        item.BaseUomCode,
        new TrackingPayload(item.LotTracked, item.SerialTracked, item.ExpiryRequired),
        item.ShelfLifeDays,
        item.IsActive,
        before is null ? null : Snapshot(before));

    internal static ItemCompanySettingsResponse SettingsView(ItemCompanySetting settings) => new(
        settings.ItemId,
        settings.LegalEntityId,
        settings.Purchasable,
        settings.Sellable,
        settings.StockManaged,
        settings.DefaultTaxCode,
        settings.PurchasingUomCode,
        settings.PurchasingTaxCode,
        settings.BuyerGroup,
        settings.SalesUomCode,
        settings.PriceListId,
        settings.SalesTaxCode,
        settings.DefaultWarehouseId,
        settings.DefaultStorageLocationId,
        settings.ReceiptStockStatus,
        settings.BaseSalesPrice,
        settings.BasePurchasePrice,
        settings.SafetyStockQuantity,
        settings.MinimumOrderQuantity,
        settings.LotMultipleQuantity,
        settings.Version);

    internal static ItemCategoryResponse CategoryView(ItemCategory category) => new(
        category.Id,
        category.Version,
        category.Code,
        category.Name,
        category.ParentId,
        category.DefaultTrackingPolicy,
        category.DefaultReceiptStockStatus,
        category.IsActive);

    internal static PriceListResponse PriceListView(PriceList priceList) => new(
        priceList.Id,
        priceList.Version,
        priceList.LegalEntityId,
        priceList.Code,
        priceList.Name,
        priceList.CurrencyCode,
        priceList.IsActive);

    internal static PriceListEntryResponse PriceListEntryView(
        PriceListEntry entry,
        IEnumerable<PriceBreak>? breaks = null) => new(
        entry.Id,
        entry.Version,
        entry.PriceListId,
        entry.ItemId,
        entry.UomCode,
        entry.UnitPrice,
        entry.EffectiveFrom,
        entry.EffectiveTo,
        entry.IsActive,
        (breaks ?? [])
            .OrderBy(x => x.MinimumQuantity)
            .Select(x => new PriceBreakResponse(x.Id, x.MinimumQuantity, x.UnitPrice, x.Version))
            .ToList());

    internal static SupplierItemPriceResponse SupplierItemPriceView(SupplierItemPrice price) => new(
        price.Id,
        price.Version,
        price.LegalEntityId,
        price.SupplierId,
        price.ItemId,
        price.UomCode,
        price.UnitPrice,
        price.CurrencyCode,
        price.EffectiveFrom,
        price.EffectiveTo,
        price.IsActive);

    internal static UomResponse UomView(Uom uom) => new(
        uom.Id,
        uom.Version,
        uom.Code,
        uom.Name,
        uom.IsActive);

    internal static UomConversionResponse ConversionView(ItemUomConversion conversion, string baseUomCode) => new(
        conversion.Id,
        conversion.ItemId,
        baseUomCode,
        conversion.UomCode,
        FactorText(conversion.Factor),
        conversion.Version);

    internal static BusinessPartnerResponse PartnerView(
        BusinessPartner partner,
        bool hasCustomerProfile,
        bool hasSupplierProfile,
        IReadOnlyList<BusinessPartnerBankAccountResponse>? bankAccounts = null) => new(
        partner.Id,
        partner.Version,
        partner.Code,
        partner.Name,
        partner.CountryCode,
        partner.IsActive,
        partner.IsCustomer,
        partner.IsSupplier,
        hasCustomerProfile,
        hasSupplierProfile,
        partner.CreatedAt,
        partner.UpdatedAt,
        partner.LegalEntityId,
        bankAccounts);

    internal static BusinessPartnerBankAccountResponse BankAccountView(BusinessPartnerBankAccount account) => new(
        account.Id,
        account.Version,
        account.PartnerId,
        account.BankName,
        account.AccountNumber,
        account.AccountHolderName,
        account.Branch,
        account.SwiftCode,
        account.CurrencyCode,
        account.IsPrimary,
        account.IsActive,
        account.CreatedAt,
        account.UpdatedAt);

    internal static PartnerAddressResponse AddressView(PartnerAddress address) => new(
        address.Id,
        address.Version,
        address.Role,
        address.LegalEntityId,
        address.Line1,
        address.Line2,
        address.City,
        address.PostalCode,
        address.CountryCode,
        address.IsDefault,
        address.IsDefault && address.Role == AddressRoles.Billing,
        address.IsDefault && address.Role == AddressRoles.Shipping,
        address.IsActive);

    internal static PartnerContactResponse ContactView(PartnerContact contact) => new(
        contact.Id,
        contact.Version,
        contact.Name,
        contact.Email,
        contact.Phone,
        contact.Role,
        contact.IsActive);

    internal static TaxRegistrationResponse TaxRegistrationView(TaxRegistration registration) => new(
        registration.Id,
        registration.Version,
        registration.CountryCode,
        registration.TaxType,
        registration.RegistrationNumber,
        registration.IsActive);

    internal static PaymentTermResponse PaymentTermView(PaymentTerm term) => new(
        term.Id,
        term.Version,
        term.Code,
        term.Name,
        term.NetDays,
        term.DiscountDays,
        term.DiscountPercent,
        term.DueDateRule,
        term.IsActive);

    internal static BusinessPartnerSnapshotPayload PartnerSnapshot(BusinessPartner partner) => new(
        partner.Id,
        partner.Code,
        partner.Name,
        partner.CountryCode,
        partner.IsCustomer,
        partner.IsSupplier,
        partner.IsActive);

    internal static BusinessPartnerEventPayload PartnerEvent(
        Guid eventId,
        Guid tenantId,
        BusinessPartner partner,
        BusinessPartner? before = null) => new(
        eventId,
        tenantId,
        partner.Id,
        partner.Code,
        partner.Name,
        partner.CountryCode,
        partner.IsCustomer,
        partner.IsSupplier,
        partner.IsActive,
        before is null ? null : PartnerSnapshot(before));

    internal static void Enqueue(
        MasterDataDbContext database,
        Guid eventId,
        Guid tenantId,
        string type,
        object payload,
        DateTimeOffset occurredAt,
        string correlationId)
    {
        database.OutboxMessages.Add(new OutboxMessage
        {
            Id = eventId,
            TenantId = tenantId,
            Type = type,
            Payload = JsonSerializer.Serialize(payload, EventSerializerOptions),
            OccurredAt = occurredAt,
            CorrelationId = correlationId
        });
    }

    internal static void EnqueuePartnerUpdated(
        MasterDataDbContext database,
        Guid eventId,
        Guid tenantId,
        BusinessPartner partner,
        DateTimeOffset occurredAt,
        BusinessPartner? before,
        string correlationId) =>
        Enqueue(
            database,
            eventId,
            tenantId,
            "BusinessPartnerUpdated",
            PartnerEvent(eventId, tenantId, partner, before),
            occurredAt,
            correlationId);
}
