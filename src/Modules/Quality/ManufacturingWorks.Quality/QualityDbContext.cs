using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

public sealed class QualityDbContext(DbContextOptions<QualityDbContext> options) : DbContext(options)
{
    public DbSet<InspectionPlan> InspectionPlans => Set<InspectionPlan>();
    public DbSet<InspectionPlanRevision> InspectionPlanRevisions => Set<InspectionPlanRevision>();
    public DbSet<InspectionCharacteristic> InspectionCharacteristics => Set<InspectionCharacteristic>();
    public DbSet<Inspection> Inspections => Set<Inspection>();
    public DbSet<InspectionResult> InspectionResults => Set<InspectionResult>();
    public DbSet<Nonconformance> Nonconformances => Set<Nonconformance>();
    public DbSet<Disposition> Dispositions => Set<Disposition>();
    public DbSet<CorrectiveAction> CorrectiveActions => Set<CorrectiveAction>();
    public DbSet<CorrectiveActionNonconformance> CorrectiveActionNonconformances => Set<CorrectiveActionNonconformance>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("quality");

        modelBuilder.Entity<InspectionPlan>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.PlanNumber }).IsUnique().HasDatabaseName("ix_inspection_plans_legal_entity_number");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId, x.SourceType })
                .IsUnique()
                .HasFilter("status = 'active'")
                .HasDatabaseName("ix_inspection_plans_active_scope");
            entity.HasIndex(x => new { x.TenantId, x.ItemId, x.SourceType, x.LegalEntityId }).HasDatabaseName("ix_inspection_plans_scope");
            entity.Property(x => x.PlanNumber).HasMaxLength(64);
            entity.Property(x => x.SourceType).HasMaxLength(32);
            entity.Property(x => x.Status).HasMaxLength(32);
        });

        modelBuilder.Entity<InspectionPlanRevision>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.InspectionPlanId, x.RevisionNumber }).IsUnique().HasDatabaseName("ix_inspection_plan_revisions_plan_number");
            entity.HasIndex(x => new { x.TenantId, x.InspectionPlanId }).HasDatabaseName("ix_inspection_plan_revisions_plan");
            entity.Property(x => x.SamplingRule).HasMaxLength(128);
        });

        modelBuilder.Entity<InspectionCharacteristic>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.RevisionId, x.Code }).IsUnique().HasDatabaseName("ix_inspection_characteristics_revision_code");
            entity.HasIndex(x => new { x.TenantId, x.RevisionId }).HasDatabaseName("ix_inspection_characteristics_revision");
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.LowerLimit).HasPrecision(18, 6);
            entity.Property(x => x.UpperLimit).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Inspection>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.InspectionNumber }).IsUnique().HasDatabaseName("ix_inspections_legal_entity_number");
            entity.HasIndex(x => new { x.TenantId, x.SourceType, x.SourceEventId }).IsUnique().HasDatabaseName("ix_inspections_source_event");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId, x.OpenedAt }).HasDatabaseName("ix_inspections_history");
            entity.HasIndex(x => new { x.TenantId, x.LotId }).HasDatabaseName("ix_inspections_lot");
            entity.HasIndex(x => new { x.TenantId, x.PlanRevisionId }).HasDatabaseName("ix_inspections_revision");
            entity.Property(x => x.InspectionNumber).HasMaxLength(64);
            entity.Property(x => x.SourceType).HasMaxLength(32);
            entity.Property(x => x.SourceEventId).HasMaxLength(128);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<InspectionResult>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.InspectionId, x.CharacteristicId }).IsUnique().HasDatabaseName("ix_inspection_results_inspection_characteristic");
            entity.HasIndex(x => new { x.TenantId, x.InspectionId }).HasDatabaseName("ix_inspection_results_inspection");
            entity.Property(x => x.CharacteristicCode).HasMaxLength(32);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Observation).HasMaxLength(512);
            entity.Property(x => x.MeasuredValue).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Nonconformance>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.NonconformanceNumber }).IsUnique().HasDatabaseName("ix_nonconformances_legal_entity_number");
            entity.HasIndex(x => new { x.TenantId, x.InspectionId, x.CharacteristicId })
                .IsUnique()
                .HasFilter("characteristic_id IS NOT NULL")
                .HasDatabaseName("ix_nonconformances_inspection_characteristic");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId, x.DetectedAt }).HasDatabaseName("ix_nonconformances_history");
            entity.HasIndex(x => new { x.TenantId, x.LotId }).HasDatabaseName("ix_nonconformances_lot");
            entity.Property(x => x.NonconformanceNumber).HasMaxLength(64);
            entity.Property(x => x.QuantityAffected).HasPrecision(18, 6);
            entity.Property(x => x.RemainingQuantity).HasPrecision(18, 6);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.ReasonCode).HasMaxLength(48);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<Disposition>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique().HasDatabaseName("ix_dispositions_idempotency");
            entity.HasIndex(x => new { x.TenantId, x.NonconformanceId, x.DecidedAt }).HasDatabaseName("ix_dispositions_nonconformance");
            entity.Property(x => x.Decision).HasMaxLength(32);
            entity.Property(x => x.TargetStatus).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<CorrectiveAction>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ActionNumber }).IsUnique().HasDatabaseName("ix_corrective_actions_legal_entity_number");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.DueDate }).HasDatabaseName("ix_corrective_actions_scope");
            entity.Property(x => x.ActionNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.RootCause).HasMaxLength(1024);
            entity.Property(x => x.ActionTaken).HasMaxLength(1024);
            entity.Property(x => x.VerificationNote).HasMaxLength(1024);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<CorrectiveActionNonconformance>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.CorrectiveActionId, x.NonconformanceId }).IsUnique().HasDatabaseName("ix_corrective_action_nonconformances_link");
            entity.HasIndex(x => new { x.TenantId, x.NonconformanceId }).HasDatabaseName("ix_corrective_action_nonconformances_nonconformance");
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt }).HasDatabaseName("ix_outbox_messages_dispatch");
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
                if (index.GetDatabaseName() is { } name)
                {
                    index.SetDatabaseName(ToSnakeCase(name));
                }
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
            var character = value[index];

            if (char.IsUpper(character))
            {
                if (index > 0 && value[index - 1] != '_' && !char.IsUpper(value[index - 1]))
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }
}
