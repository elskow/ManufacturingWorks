using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public DbSet<StockLedgerEntry> StockLedgerEntries => Set<StockLedgerEntry>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<ReservationConsumptionRecord> ReservationConsumptions => Set<ReservationConsumptionRecord>();
    public DbSet<Lot> Lots => Set<Lot>();
    public DbSet<SerialNumber> SerialNumbers => Set<SerialNumber>();
    public DbSet<LotGenealogy> LotGenealogy => Set<LotGenealogy>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<StockTransferLine> StockTransferLines => Set<StockTransferLine>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockAdjustmentLine> StockAdjustmentLines => Set<StockAdjustmentLine>();
    public DbSet<CycleCount> CycleCounts => Set<CycleCount>();
    public DbSet<CycleCountLine> CycleCountLines => Set<CycleCountLine>();
    public DbSet<StockPosting> StockPostings => Set<StockPosting>();
    public DbSet<PostingKey> PostingKeys => Set<PostingKey>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<StockDisposition> StockDispositions => Set<StockDisposition>();
    public DbSet<StockDispositionLine> StockDispositionLines => Set<StockDispositionLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("inventory");

        modelBuilder.Entity<StockLedgerEntry>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId, x.PostedAt });
            entity.HasIndex(x => new { x.TenantId, x.PostingId });
            entity.HasIndex(x => new { x.TenantId, x.EventId });
            entity.HasIndex(x => new
                {
                    x.TenantId,
                    x.LegalEntityId,
                    x.ItemId,
                    x.WarehouseId,
                    x.StorageLocationId,
                    x.LotId,
                    x.SerialId,
                    x.StockStatus,
                })
                .HasDatabaseName("ix_stock_ledger_entries_stock_key");
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.SourceModule).HasMaxLength(48);
            entity.Property(x => x.SourceType).HasMaxLength(48);
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitCost).HasPrecision(18, 6);
            entity.Property(x => x.Value).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StockBalance>(entity =>
        {
            entity.HasIndex(x => new
                {
                    x.TenantId,
                    x.LegalEntityId,
                    x.ItemId,
                    x.WarehouseId,
                    x.StorageLocationId,
                    x.LotId,
                    x.SerialId,
                    x.StockStatus,
                })
                .IsUnique()
                .AreNullsDistinct(false);
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.Reserved).HasPrecision(18, 6);
            entity.Property(x => x.Value).HasPrecision(18, 6);
            entity.Property(x => x.AverageCost).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Reservation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ExpiresAt, x.ReleasedAt });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId });
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.DemandModule).HasMaxLength(48);
            entity.Property(x => x.DemandType).HasMaxLength(48);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.ReleasedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.ConsumedQuantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<ReservationConsumptionRecord>(entity =>
        {
            entity.ToTable("ReservationConsumptions");
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ReservationId });
            entity.HasOne<Reservation>()
                .WithMany()
                .HasForeignKey(x => x.ReservationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.RemainingOpenQuantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Lot>(entity =>
        {
            entity.ToTable("Lots");
            entity.HasIndex(x => new { x.TenantId, x.ItemId, x.Code }).IsUnique();
            entity.Property(x => x.Code).HasMaxLength(64);
        });

        modelBuilder.Entity<SerialNumber>(entity =>
        {
            entity.ToTable("SerialNumbers");
            entity.HasIndex(x => new { x.TenantId, x.ItemId, x.Code }).IsUnique();
            entity.Property(x => x.Code).HasMaxLength(64);
        });

        modelBuilder.Entity<LotGenealogy>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.InputLotId });
            entity.HasIndex(x => new { x.TenantId, x.OutputLotId });
            entity.Property(x => x.SourceModule).HasMaxLength(48);
            entity.Property(x => x.SourceType).HasMaxLength(48);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StockTransfer>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.Status, x.PlannedArrivalAt });
            entity.Property(x => x.Reference).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<StockTransferLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.TransferId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitCost).HasPrecision(18, 6);
            entity.Property(x => x.Value).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StockAdjustment>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CreatedAt });
            entity.Property(x => x.Number).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.ReasonCode).HasMaxLength(48);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.QuantityDelta).HasPrecision(18, 6);
            entity.Property(x => x.ValueDelta).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StockAdjustmentLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.AdjustmentId });
            entity.HasIndex(x => new { x.TenantId, x.ReversalOfEntryId });
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.QuantityDelta).HasPrecision(18, 6);
            entity.Property(x => x.UnitCost).HasPrecision(18, 6);
            entity.Property(x => x.ValueDelta).HasPrecision(18, 6);
        });

        modelBuilder.Entity<CycleCount>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CountedAt });
            entity.Property(x => x.Number).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<CycleCountLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.CycleCountId });
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.ProjectedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.CountedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.DifferenceQuantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StockPosting>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.PostedAt });
            entity.Property(x => x.Kind).HasMaxLength(48);
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.SourceModule).HasMaxLength(48);
            entity.Property(x => x.SourceType).HasMaxLength(48);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.TotalValue).HasPrecision(18, 6);
            entity.Property(x => x.AccountingStatus).HasMaxLength(32);
            entity.Property(x => x.JournalEntryNumber).HasMaxLength(64);
            entity.Property(x => x.AccountingCode).HasMaxLength(64);
        });

        modelBuilder.Entity<PostingKey>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Kind, x.IdempotencyKey }).IsUnique();
            entity.Property(x => x.Kind).HasMaxLength(48);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt });
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<StockDisposition>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Reference });
            entity.Property(x => x.Reference).HasMaxLength(64);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<StockDispositionLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispositionId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.PriorStatus).HasMaxLength(32);
            entity.Property(x => x.NewStatus).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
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
