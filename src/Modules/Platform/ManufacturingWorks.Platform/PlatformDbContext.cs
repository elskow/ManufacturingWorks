using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ManufacturingWorks.Platform;

public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<LegalEntity> LegalEntities => Set<LegalEntity>();
    public DbSet<Facility> Facilities => Set<Facility>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<StorageLocation> StorageLocations => Set<StorageLocation>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<DocumentSeries> DocumentSeries => Set<DocumentSeries>();
    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<UserSession> Sessions => Set<UserSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("platform");

        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.HasIndex(x => x.ProvisioningRequestKey).IsUnique();
        });

        modelBuilder.Entity<Organization>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<LegalEntity>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<Facility>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<Warehouse>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<StorageLocation>(entity =>
        {
            entity.HasIndex(x => new { x.WarehouseId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.WarehouseId, x.IsDefault }).IsUnique().HasFilter("is_default");
        });

        modelBuilder.Entity<Department>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<DocumentSeries>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Module, x.DocumentType, x.LegalEntityId, x.Year }).IsUnique();
        });

        modelBuilder.Entity<AuditRecord>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.OccurredAt });
            entity.HasIndex(x => x.CorrelationId);
            entity.Property(x => x.BeforeJson).HasColumnType("jsonb");
            entity.Property(x => x.AfterJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.HasIndex(x => x.Email).IsUnique();
        });

        modelBuilder.Entity<Membership>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
        });

        modelBuilder.Entity<RoleAssignment>(entity =>
        {
            entity.HasIndex(x => new { x.MembershipId, x.RoleCode });
            entity.HasIndex(x => new { x.RoleCode, x.ScopeType, x.ScopeId });
        });

        modelBuilder.Entity<Invitation>(entity =>
        {
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.Email });
        });

        modelBuilder.Entity<UserSession>(entity =>
        {
            entity.HasIndex(x => x.RefreshTokenHash).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.RevokedAt });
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
