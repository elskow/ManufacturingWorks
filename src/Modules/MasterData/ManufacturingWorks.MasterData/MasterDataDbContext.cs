using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ManufacturingWorks.MasterData;

public sealed class MasterDataDbContext(DbContextOptions<MasterDataDbContext> options) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();
    public DbSet<ItemCategory> ItemCategories => Set<ItemCategory>();
    public DbSet<Uom> Uoms => Set<Uom>();
    public DbSet<ItemUomConversion> ItemUomConversions => Set<ItemUomConversion>();
    public DbSet<ItemCompanySetting> ItemCompanySettings => Set<ItemCompanySetting>();
    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<BusinessPartner> BusinessPartners => Set<BusinessPartner>();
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
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(200);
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
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.ItemId, x.LegalEntityId }).IsUnique();
            entity.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Currency>(entity =>
        {
            entity.Property(x => x.Code).HasMaxLength(3);
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<BusinessPartner>(entity =>
        {
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.CountryCode).HasMaxLength(2);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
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
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerProfile>(entity =>
        {
            entity.Property(x => x.CreditLimit).HasPrecision(18, 2);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.PartnerId, x.LegalEntityId }).IsUnique();
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PaymentTerm>().WithMany().HasForeignKey(x => x.PaymentTermId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupplierProfile>(entity =>
        {
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.PartnerId, x.LegalEntityId }).IsUnique();
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PaymentTerm>().WithMany().HasForeignKey(x => x.PaymentTermId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PaymentTerm>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("payment_terms_net_days_check", "net_days BETWEEN 1 AND 365");
                table.HasCheckConstraint(
                    "payment_terms_discount_check",
                    "(discount_days IS NULL AND discount_percent IS NULL) OR (discount_days IS NOT NULL AND discount_percent IS NOT NULL AND discount_days > 0 AND discount_days < net_days)");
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
                "tax_type IN ('VAT', 'EXCISE', 'OTHER')"));
            entity.Property(x => x.CountryCode).HasMaxLength(2);
            entity.Property(x => x.TaxType).HasMaxLength(16);
            entity.Property(x => x.RegistrationNumber).HasMaxLength(32);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.PartnerId, x.CountryCode, x.TaxType }).IsUnique();
            entity.HasOne<BusinessPartner>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.Payload).HasColumnType("text");
            entity.HasIndex(x => new { x.TenantId, x.OccurredAt });
            entity.HasIndex(x => x.DispatchedAt);
        });

        ApplySnakeCaseNames(modelBuilder);
    }

    private static void ApplySnakeCaseNames(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var table = entityType.GetTableName();

            if (table is not null)
            {
                entityType.SetTableName(ToSnakeCase(table));
            }

            foreach (var property in entityType.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }

            foreach (var key in entityType.GetKeys())
            {
                key.SetName(ToSnakeCase(key.GetName() ?? ""));
            }

            foreach (var index in entityType.GetIndexes())
            {
                index.SetDatabaseName(ToSnakeCase(index.GetDatabaseName() ?? ""));
            }

            foreach (var foreignKey in entityType.GetForeignKeys())
            {
                foreignKey.SetConstraintName(ToSnakeCase(foreignKey.GetConstraintName() ?? ""));
            }
        }
    }

    private static string ToSnakeCase(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var builder = new System.Text.StringBuilder(value.Length + 8);

        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];

            if (char.IsUpper(current))
            {
                if (index > 0 && value[index - 1] != '_' && !char.IsUpper(value[index - 1]))
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(current));
                continue;
            }

            builder.Append(current);
        }

        return builder.ToString();
    }
}
