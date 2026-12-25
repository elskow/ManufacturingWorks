using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public DbSet<StockLedgerEntry> StockLedgerEntries => Set<StockLedgerEntry>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<PickTask> PickTasks => Set<PickTask>();
    public DbSet<PickTaskLine> PickTaskLines => Set<PickTaskLine>();
    public DbSet<StockValuation> StockValuations => Set<StockValuation>();
    public DbSet<InventoryCostLayer> InventoryCostLayers => Set<InventoryCostLayer>();
    public DbSet<InventoryCostLayerAllocation> InventoryCostLayerAllocations => Set<InventoryCostLayerAllocation>();
    public DbSet<InventorySetting> InventorySettings => Set<InventorySetting>();
    public DbSet<StandardCost> StandardCosts => Set<StandardCost>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<ReservationConsumptionRecord> ReservationConsumptions => Set<ReservationConsumptionRecord>();
    public DbSet<ReservationReleaseRecord> ReservationReleases => Set<ReservationReleaseRecord>();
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
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.PostedAt, x.Id });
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
                    x.Ownership,
                    x.OwnerPartyId
                })
                .HasDatabaseName("ix_stock_ledger_entries_stock_key");
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Ownership).HasMaxLength(16);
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
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Id });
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
                    x.Ownership,
                    x.OwnerPartyId
                })
                .IsUnique()
                .AreNullsDistinct(false);
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Ownership).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.Reserved).HasPrecision(18, 6);
            entity.Property(x => x.Value).HasPrecision(18, 6);
            entity.Property(x => x.AverageCost).HasPrecision(18, 6);
        });

        modelBuilder.Entity<PickTask>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<PickTaskLine>(entity =>
        {
            entity.HasIndex(x => new { x.PickTaskId, x.LineNumber }).IsUnique();
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.PickedQuantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StockValuation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId, x.Ownership, x.OwnerPartyId }).IsUnique().AreNullsDistinct(false);
            entity.Property(x => x.Ownership).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.Value).HasPrecision(18, 4);
            entity.Property(x => x.AverageCost).HasPrecision(18, 4);
        });

        modelBuilder.Entity<InventoryCostLayer>(entity =>
        {
            entity.ToTable("inventory_cost_layers", "inventory", table =>
            {
                table.HasCheckConstraint(
                    "ck_inventory_cost_layers_remaining_quantity",
                    "remaining_quantity >= 0 AND remaining_quantity <= original_quantity");
                table.HasCheckConstraint(
                    "ck_inventory_cost_layers_original_quantity",
                    "original_quantity > 0");
                table.HasCheckConstraint(
                    "ck_inventory_cost_layers_remaining_value",
                    "remaining_value >= 0");
                table.HasCheckConstraint(
                    "ck_inventory_cost_layers_original_value",
                    "original_value >= 0");
            });
            entity.HasIndex(x => new { x.TenantId, x.SourceLedgerEntryId, x.SourceLineNumber })
                .IsUnique()
                .HasFilter("source_ledger_entry_id IS NOT NULL");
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
                x.Ownership,
                x.OwnerPartyId,
                x.RemainingQuantity
            });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId, x.ReceivedAt });
            entity.HasOne<StockLedgerEntry>()
                .WithMany()
                .HasForeignKey(x => x.SourceLedgerEntryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Ownership).HasMaxLength(16);
            entity.Property(x => x.OriginalQuantity).HasPrecision(18, 6);
            entity.Property(x => x.RemainingQuantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitCost).HasPrecision(18, 6);
            entity.Property(x => x.OriginalValue).HasPrecision(18, 6);
            entity.Property(x => x.RemainingValue).HasPrecision(18, 6);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<InventoryCostLayerAllocation>(entity =>
        {
            entity.ToTable("inventory_cost_layer_allocations", "inventory");
            entity.HasIndex(x => new { x.TenantId, x.LayerId });
            entity.HasIndex(x => new { x.TenantId, x.IssueLedgerEntryId });
            entity.HasOne<InventoryCostLayer>()
                .WithMany()
                .HasForeignKey(x => x.LayerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<StockLedgerEntry>()
                .WithMany()
                .HasForeignKey(x => x.IssueLedgerEntryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitCost).HasPrecision(18, 6);
            entity.Property(x => x.Value).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StandardCost>(entity =>
        {
            entity.ToTable("standard_costs", "inventory", table =>
            {
                table.HasCheckConstraint("ck_standard_costs_unit_cost", "unit_cost >= 0");
            });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId }).IsUnique();
            entity.Property(x => x.UnitCost).HasPrecision(18, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<InventorySetting>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId }).IsUnique();
            entity.Property(x => x.TransitTimeoutDays).HasDefaultValue(7);
            entity.Property(x => x.ReservationExpiryDays).HasDefaultValue(30);
            entity.Property(x => x.ValuationMethod).HasMaxLength(32).HasDefaultValue(InventoryValuationMethods.MovingAverage);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<Reservation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ExpiresAt, x.ReleasedAt });
            entity.HasIndex(x => new { x.ReleasedAt, x.ExpiresAt });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId });
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Ownership).HasMaxLength(16);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.DemandModule).HasMaxLength(48);
            entity.Property(x => x.DemandType).HasMaxLength(48);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.ReleaseReason).HasMaxLength(32);
            entity.Property(x => x.ReleasedBy).HasMaxLength(64);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.ReleasedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.ConsumedQuantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<ReservationReleaseRecord>(entity =>
        {
            entity.ToTable("ReservationReleases");
            entity.HasIndex(x => new { x.TenantId, x.ReservationId });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
            entity.HasOne<Reservation>()
                .WithMany()
                .HasForeignKey(x => x.ReservationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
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
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.RemainingOpenQuantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Lot>(entity =>
        {
            entity.ToTable("Lots");
            entity.HasIndex(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.ItemId, x.Code }).IsUnique();
            entity.Property(x => x.Code).HasMaxLength(64);
        });

        modelBuilder.Entity<SerialNumber>(entity =>
        {
            entity.ToTable("SerialNumbers");
            entity.HasIndex(x => new { x.TenantId, x.Id });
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
            entity.HasIndex(x => new { x.TenantId, x.Status, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.Status, x.PlannedArrivalAt });
            entity.Property(x => x.Reference).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<StockTransferLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.TransferId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.FromOwnership).HasMaxLength(16);
            entity.Property(x => x.ToOwnership).HasMaxLength(16);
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
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.QuantityDelta).HasPrecision(18, 6);
            entity.Property(x => x.ValueDelta).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StockAdjustmentLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.AdjustmentId });
            entity.HasIndex(x => new { x.TenantId, x.ReversalOfEntryId });
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Ownership).HasMaxLength(16);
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
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<CycleCountLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.CycleCountId });
            entity.Property(x => x.StockStatus).HasMaxLength(32);
            entity.Property(x => x.Ownership).HasMaxLength(16);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.ProjectedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.CountedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.DifferenceQuantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<StockPosting>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.PostedAt });
            entity.HasIndex(x => x.PostedAt)
                .HasDatabaseName("ix_stock_postings_accounting_pending")
                .HasFilter("accounting_status IN ('pending', 'failed') AND accounting_event_type <> ''");
            entity.Property(x => x.Kind).HasMaxLength(48);
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.SourceModule).HasMaxLength(48);
            entity.Property(x => x.SourceType).HasMaxLength(48);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.TotalValue).HasPrecision(18, 6);
            entity.Property(x => x.AccountingEventType).HasMaxLength(64);
            entity.Property(x => x.AccountingStatus).HasMaxLength(32);
            entity.Property(x => x.JournalEntryNumber).HasMaxLength(64);
            entity.Property(x => x.AccountingCode).HasMaxLength(64);
            entity.Property(x => x.VarianceValue).HasPrecision(18, 6);
            entity.Property(x => x.VarianceAccountingEventType).HasMaxLength(64);
            entity.Property(x => x.VarianceAccountingStatus).HasMaxLength(32);
            entity.Property(x => x.VarianceJournalEntryNumber).HasMaxLength(64);
            entity.Property(x => x.VarianceAccountingCode).HasMaxLength(64);
        });

        modelBuilder.Entity<PostingKey>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Kind, x.IdempotencyKey }).IsUnique();
            entity.Property(x => x.Kind).HasMaxLength(48);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.RequestFingerprint).HasMaxLength(64).HasDefaultValue("");
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt });
            entity.HasIndex(x => new { x.DispatchedAt, x.OccurredAt });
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
            entity.Property(x => x.Ownership).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<CycleCount>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Reservation>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<StockAdjustment>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<StockBalance>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<StockTransfer>().HasIndex(x => new { x.TenantId, x.Id });

        SnakeCaseNaming.Apply(modelBuilder);
    }
}
