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
