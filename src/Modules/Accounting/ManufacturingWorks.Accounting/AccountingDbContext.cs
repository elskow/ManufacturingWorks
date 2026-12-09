using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class AccountingDbContext(DbContextOptions<AccountingDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<FiscalPeriod> FiscalPeriods => Set<FiscalPeriod>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<PostingRule> PostingRules => Set<PostingRule>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("accounting");

        modelBuilder.Entity<Account>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.IsActive });
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(128);
            entity.Property(x => x.AccountType).HasMaxLength(16);
            entity.Property(x => x.NormalBalance).HasMaxLength(8);
            entity.Property(x => x.ControlKind).HasMaxLength(32);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<FiscalPeriod>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Year, x.Month }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status });
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<JournalEntry>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SourceType, x.SourceId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey })
                .IsUnique()
                .HasFilter("idempotency_key IS NOT NULL");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.EntryDate });
            entity.HasIndex(x => new { x.TenantId, x.FiscalPeriodId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.SourceId });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.SourceModule).HasMaxLength(48);
            entity.Property(x => x.SourceType).HasMaxLength(64);
            entity.Property(x => x.EventType).HasMaxLength(64);
            entity.Property(x => x.Description).HasMaxLength(512);
            entity.Property(x => x.Reason).HasMaxLength(512);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<JournalLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.JournalEntryId, x.LineNo }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.AccountId });
            entity.Property(x => x.Debit).HasPrecision(18, 4);
            entity.Property(x => x.Credit).HasPrecision(18, 4);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Description).HasMaxLength(256);
            entity.Property(x => x.Dimensions).HasColumnType("jsonb");
        });

        modelBuilder.Entity<PostingRule>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.RuleId, x.Version }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.EventType })
                .IsUnique()
                .HasFilter("is_active");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.EventType, x.IsActive });
            entity.Property(x => x.EventType).HasMaxLength(64);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt });
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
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
