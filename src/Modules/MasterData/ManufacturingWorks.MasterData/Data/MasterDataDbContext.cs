using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ManufacturingWorks.MasterData;

public sealed class MasterDataDbContext(
    DbContextOptions<MasterDataDbContext> options,
    IDataProtectionProvider? dataProtectionProvider = null) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();
    public DbSet<ItemBarcode> ItemBarcodes => Set<ItemBarcode>();
    public DbSet<ItemCategory> ItemCategories => Set<ItemCategory>();
    public DbSet<Uom> Uoms => Set<Uom>();
    public DbSet<ItemUomConversion> ItemUomConversions => Set<ItemUomConversion>();
    public DbSet<ItemCompanySetting> ItemCompanySettings => Set<ItemCompanySetting>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<PriceListEntry> PriceListEntries => Set<PriceListEntry>();
    public DbSet<PriceBreak> PriceBreaks => Set<PriceBreak>();
    public DbSet<SupplierItemPrice> SupplierItemPrices => Set<SupplierItemPrice>();
    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<BusinessPartner> BusinessPartners => Set<BusinessPartner>();
    public DbSet<BusinessPartnerBankAccount> BusinessPartnerBankAccounts => Set<BusinessPartnerBankAccount>();
    public DbSet<PartnerAddress> PartnerAddresses => Set<PartnerAddress>();
    public DbSet<PartnerContact> PartnerContacts => Set<PartnerContact>();
    public DbSet<CustomerProfile> CustomerProfiles => Set<CustomerProfile>();
    public DbSet<SupplierProfile> SupplierProfiles => Set<SupplierProfile>();
    public DbSet<PaymentTerm> PaymentTerms => Set<PaymentTerm>();
    public DbSet<TaxRegistration> TaxRegistrations => Set<TaxRegistration>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("masterdata");

        modelBuilder.Entity<Item>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "items_item_type_check",
                    "item_type IN ('raw_material', 'packaging', 'component', 'semi_finished', 'finished_good', 'consumable', 'service', 'non_stock')");
                table.HasCheckConstraint(
                    "items_tracking_policy_check",
                    "NOT (lot_tracked AND serial_tracked) AND (NOT expiry_required OR lot_tracked)");
                table.HasCheckConstraint(
                    "items_shelf_life_days_check",
                    "shelf_life_days IS NULL OR (shelf_life_days BETWEEN 1 AND 36500)");
            });
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Description).HasMaxLength(2000);
            entity.Property(x => x.ItemType).HasMaxLength(32);
            entity.Property(x => x.BaseUomCode).HasMaxLength(32);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            entity.HasOne<ItemCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ItemCategory>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "item_categories_default_tracking_policy_check",
                    "default_tracking_policy IN ('none', 'lot', 'serial')");
                table.HasCheckConstraint(
                    "item_categories_default_receipt_stock_status_check",
                    "default_receipt_stock_status IN ('available', 'quality_hold')");
            });
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.DefaultTrackingPolicy).HasMaxLength(32).HasDefaultValue("none");
            entity.Property(x => x.DefaultReceiptStockStatus).HasMaxLength(32).HasDefaultValue("available");
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            entity.HasOne<ItemCategory>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Uom>(entity =>
        {
            entity.ToTable("uoms");
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(80);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<ItemBarcode>(entity =>
        {
            entity.ToTable(table => table.HasCheckConstraint(
                "item_barcodes_type_check",
                "type IN ('gtin-8', 'gtin-12', 'gtin-13', 'gtin-14', 'barcode')"));
            entity.Property(x => x.Type).HasMaxLength(16);
            entity.Property(x => x.Value).HasMaxLength(64);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.Value }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId });
            entity.HasIndex(x => new { x.ItemId, x.IsPrimary }).IsUnique().HasFilter("is_primary");
            entity.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ItemUomConversion>(entity =>
        {
            entity.Property(x => x.UomCode).HasMaxLength(32);
            entity.Property(x => x.Factor).HasPrecision(18, 8);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.ItemId, x.UomCode }).IsUnique();
            entity.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ItemCompanySetting>(entity =>
        {
            entity.Property(x => x.DefaultTaxCode).HasMaxLength(32);
            entity.Property(x => x.PurchasingUomCode).HasMaxLength(32);
            entity.Property(x => x.PurchasingTaxCode).HasMaxLength(32);
            entity.Property(x => x.BuyerGroup).HasMaxLength(64);
            entity.Property(x => x.SalesUomCode).HasMaxLength(32);
            entity.Property(x => x.SalesTaxCode).HasMaxLength(32);
            entity.Property(x => x.ReceiptStockStatus).HasMaxLength(32);
            entity.Property(x => x.BaseSalesPrice).HasPrecision(18, 4);
            entity.Property(x => x.BasePurchasePrice).HasPrecision(18, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.ItemId, x.LegalEntityId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PriceListId });
            entity.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PriceList>().WithMany().HasForeignKey(x => x.PriceListId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PriceList>(entity =>
        {
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.CurrencyCode).HasMaxLength(3);
            entity.Property(x => x.IsActive).HasDefaultValue(true);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.IsActive });
        });

        modelBuilder.Entity<PriceListEntry>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "price_list_entries_date_range_check",
                    "effective_to IS NULL OR effective_to >= effective_from");
                table.HasCheckConstraint("price_list_entries_unit_price_check", "unit_price > 0");
            });
            entity.Property(x => x.UomCode).HasMaxLength(32);
            entity.Property(x => x.UnitPrice).HasPrecision(18, 4);
            entity.Property(x => x.IsActive).HasDefaultValue(true);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.PriceListId, x.ItemId, x.IsActive, x.EffectiveFrom });
            entity.HasOne<PriceList>().WithMany().HasForeignKey(x => x.PriceListId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PriceBreak>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("price_breaks_minimum_quantity_check", "minimum_quantity > 0");
                table.HasCheckConstraint("price_breaks_unit_price_check", "unit_price >= 0");
            });
            entity.Property(x => x.MinimumQuantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(18, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.PriceListEntryId, x.MinimumQuantity }).IsUnique();
            entity.HasOne<PriceListEntry>().WithMany().HasForeignKey(x => x.PriceListEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupplierItemPrice>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "supplier_item_prices_date_range_check",
                    "effective_to IS NULL OR effective_to >= effective_from");
                table.HasCheckConstraint("supplier_item_prices_unit_price_check", "unit_price > 0");
            });
            entity.Property(x => x.UomCode).HasMaxLength(32);
            entity.Property(x => x.UnitPrice).HasPrecision(18, 4);
            entity.Property(x => x.CurrencyCode).HasMaxLength(3);
            entity.Property(x => x.IsActive).HasDefaultValue(true);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.SupplierId, x.ItemId, x.IsActive, x.EffectiveFrom });
            entity.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Currency>(entity =>
        {
            entity.Property(x => x.Code).HasMaxLength(3);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<ExchangeRate>(entity =>
        {
            entity.Property(x => x.FromCurrency).HasMaxLength(3);
            entity.Property(x => x.ToCurrency).HasMaxLength(3);
            entity.Property(x => x.Rate).HasPrecision(18, 8);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.FromCurrency, x.ToCurrency, x.EffectiveFrom }).IsUnique();
        });

        modelBuilder.Entity<BusinessPartner>(entity =>
        {
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.CountryCode).HasMaxLength(2);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<BusinessPartnerBankAccount>(entity =>
        {
            entity.Property(x => x.BankName).HasMaxLength(120);
            entity.Property(x => x.AccountNumber).HasMaxLength(64);
            entity.Property(x => x.AccountHolderName).HasMaxLength(200);
            entity.Property(x => x.Branch).HasMaxLength(120);
            entity.Property(x => x.SwiftCode).HasMaxLength(11);
            entity.Property(x => x.CurrencyCode).HasMaxLength(3);
            entity.Property(x => x.IsActive).HasDefaultValue(true);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.PartnerId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.PartnerId, x.AccountNumber })
                .IsUnique()
                .HasFilter("is_active")
                .HasDatabaseName("ux_business_partner_bank_accounts_active_account");
            entity.HasIndex(x => new { x.TenantId, x.PartnerId })
                .IsUnique()
                .HasFilter("is_active AND is_primary")
                .HasDatabaseName("ux_business_partner_bank_accounts_primary");
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PartnerAddress>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "partner_addresses_role_check",
                    "role IN ('billing', 'shipping', 'registered')");
                table.HasCheckConstraint(
                    "partner_addresses_registered_default_check",
                    "role <> 'registered' OR is_default = FALSE");
            });
            entity.Property(x => x.Role).HasMaxLength(16);
            entity.Property(x => x.Line1).HasMaxLength(200);
            entity.Property(x => x.Line2).HasMaxLength(200);
            entity.Property(x => x.City).HasMaxLength(120);
            entity.Property(x => x.PostalCode).HasMaxLength(20);
            entity.Property(x => x.CountryCode).HasMaxLength(2);
            entity.Property(x => x.IsActive).HasDefaultValue(true);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.PartnerId });
            entity.HasIndex(x => new { x.PartnerId, x.LegalEntityId, x.Role })
                .IsUnique()
                .HasFilter("is_default")
                .HasDatabaseName("ux_partner_addresses_default");
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PartnerContact>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.Property(x => x.Email).HasMaxLength(254);
            entity.Property(x => x.Phone).HasMaxLength(32);
            entity.Property(x => x.Role).HasMaxLength(32);
            entity.Property(x => x.IsActive).HasDefaultValue(true);
            entity.Property(x => x.Version).IsConcurrencyToken().HasDefaultValue(1);
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerProfile>(entity =>
        {
            entity.Property(x => x.CreditLimit).HasPrecision(18, 2);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.SalesCurrencyCode).HasMaxLength(3);
            entity.Property(x => x.CreditLimitReference).HasMaxLength(64);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.PartnerId, x.LegalEntityId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PriceListId });
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PaymentTerm>().WithMany().HasForeignKey(x => x.PaymentTermId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PriceList>().WithMany().HasForeignKey(x => x.PriceListId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupplierProfile>(entity =>
        {
            entity.Property(x => x.PurchasingCurrencyCode).HasMaxLength(3);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.PartnerId, x.LegalEntityId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.TaxRegistrationId });
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PaymentTerm>().WithMany().HasForeignKey(x => x.PaymentTermId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<TaxRegistration>().WithMany().HasForeignKey(x => x.TaxRegistrationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PaymentTerm>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("payment_terms_net_days_check", "net_days BETWEEN 0 AND 365");
                table.HasCheckConstraint(
                    "payment_terms_discount_check",
                    "(discount_days IS NULL AND discount_percent IS NULL) OR (discount_days IS NOT NULL AND discount_percent IS NOT NULL AND discount_days >= 0 AND discount_days <= net_days AND discount_percent >= 0 AND discount_percent <= 100)");
                table.HasCheckConstraint(
                    "payment_terms_due_date_rule_check",
                    "due_date_rule IN ('invoice_date', 'end_of_month')");
            });
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.DiscountPercent).HasPrecision(9, 4);
            entity.Property(x => x.DueDateRule).HasMaxLength(16);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<TaxRegistration>(entity =>
        {
            entity.ToTable(table => table.HasCheckConstraint(
                "tax_registrations_tax_type_check",
                "tax_type IN ('VAT', 'EXCISE', 'OTHER', 'NPWP', 'NIK')"));
            entity.Property(x => x.CountryCode).HasMaxLength(2);
            entity.Property(x => x.TaxType).HasMaxLength(16);
            if (dataProtectionProvider is not null)
            {
                entity.Property(x => x.RegistrationNumber)
                    .HasConversion(new TaxRegistrationNumberConverter(
                        dataProtectionProvider.CreateProtector("ManufacturingWorks.MasterData.TaxRegistration.v1")));
            }
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.PartnerId, x.CountryCode, x.TaxType }).IsUnique();
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.Payload).HasColumnType("text");
            entity.HasIndex(x => new { x.TenantId, x.OccurredAt });
            entity.HasIndex(x => new { x.DispatchedAt, x.OccurredAt });
        });

        modelBuilder.Entity<BusinessPartner>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<BusinessPartnerBankAccount>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Currency>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<ItemCategory>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Item>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<ItemBarcode>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<PartnerContact>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<PaymentTerm>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<PriceList>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<PriceListEntry>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<PriceBreak>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<SupplierItemPrice>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<TaxRegistration>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Uom>().HasIndex(x => new { x.TenantId, x.Id });

        SnakeCaseNaming.Apply(modelBuilder);
    }
}
