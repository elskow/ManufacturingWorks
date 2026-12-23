using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

public sealed class QualityDbContext(DbContextOptions<QualityDbContext> options) : DbContext(options)
{
    public DbSet<InspectionPlan> InspectionPlans => Set<InspectionPlan>();
    public DbSet<InspectionPlanRevision> InspectionPlanRevisions => Set<InspectionPlanRevision>();
    public DbSet<InspectionCharacteristic> InspectionCharacteristics => Set<InspectionCharacteristic>();
    public DbSet<Inspection> Inspections => Set<Inspection>();
    public DbSet<InspectionResult> InspectionResults => Set<InspectionResult>();
    public DbSet<InspectionResultAmendment> InspectionResultAmendments => Set<InspectionResultAmendment>();
    public DbSet<MeasurementEquipment> MeasurementEquipment => Set<MeasurementEquipment>();
    public DbSet<CalibrationRecord> CalibrationRecords => Set<CalibrationRecord>();
    public DbSet<Nonconformance> Nonconformances => Set<Nonconformance>();
    public DbSet<QualityReasonCode> QualityReasonCodes => Set<QualityReasonCode>();
    public DbSet<CertificateOfAnalysis> CertificatesOfAnalysis => Set<CertificateOfAnalysis>();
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
            entity.Property(x => x.CharacteristicType).HasMaxLength(16);
            entity.Property(x => x.LowerLimit).HasPrecision(18, 6);
            entity.Property(x => x.UpperLimit).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Inspection>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.InspectionNumber }).IsUnique().HasDatabaseName("ix_inspections_legal_entity_number");
            entity.HasIndex(x => new { x.TenantId, x.SourceType, x.SourceEventId })
                .IsUnique()
                .HasFilter("reinspection_of_inspection_id IS NULL")
                .HasDatabaseName("ix_inspections_source_event");
            entity.HasIndex(x => new { x.TenantId, x.ReinspectionOfInspectionId }).HasDatabaseName("ix_inspections_reinspection_of");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId, x.OpenedAt }).HasDatabaseName("ix_inspections_history");
            entity.HasIndex(x => new { x.TenantId, x.LotId }).HasDatabaseName("ix_inspections_lot");
            entity.HasIndex(x => new { x.TenantId, x.PlanRevisionId }).HasDatabaseName("ix_inspections_revision");
            entity.Property(x => x.InspectionNumber).HasMaxLength(64);
            entity.Property(x => x.SourceType).HasMaxLength(32);
            entity.Property(x => x.SourceEventId).HasMaxLength(128);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.ReleasedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.SampleCount).HasDefaultValue(1);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<InspectionResult>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.InspectionId, x.CharacteristicId, x.SampleNumber }).IsUnique().HasDatabaseName("ix_inspection_results_inspection_characteristic_sample");
            entity.HasIndex(x => new { x.TenantId, x.InspectionId }).HasDatabaseName("ix_inspection_results_inspection");
            entity.HasIndex(x => new { x.TenantId, x.EquipmentId }).HasDatabaseName("ix_inspection_results_equipment");
            entity.Property(x => x.CharacteristicCode).HasMaxLength(32);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Observation).HasMaxLength(512);
            entity.Property(x => x.MeasuredValue).HasPrecision(18, 6);
            entity.Property(x => x.SampleNumber).HasDefaultValue(1);
        });

        modelBuilder.Entity<InspectionResultAmendment>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.InspectionId, x.AmendedAt }).HasDatabaseName("ix_inspection_result_amendments_inspection");
            entity.HasIndex(x => new { x.TenantId, x.InspectionResultId }).HasDatabaseName("ix_inspection_result_amendments_result");
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.PreviousObservation).HasMaxLength(512);
            entity.Property(x => x.NewObservation).HasMaxLength(512);
            entity.Property(x => x.PreviousMeasuredValue).HasPrecision(18, 6);
            entity.Property(x => x.NewMeasuredValue).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Nonconformance>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.NonconformanceNumber }).IsUnique().HasDatabaseName("ix_nonconformances_legal_entity_number");
            entity.HasIndex(x => new { x.TenantId, x.InspectionId, x.CharacteristicId, x.SampleNumber })
                .IsUnique()
                .HasFilter("characteristic_id IS NOT NULL")
                .HasDatabaseName("ix_nonconformances_inspection_characteristic_sample");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ItemId, x.DetectedAt }).HasDatabaseName("ix_nonconformances_history");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Severity, x.SourceType }).HasDatabaseName("ix_nonconformances_lifecycle_filters");
            entity.HasIndex(x => new { x.TenantId, x.OwnerId }).HasDatabaseName("ix_nonconformances_owner");
            entity.HasIndex(x => new { x.TenantId, x.LotId }).HasDatabaseName("ix_nonconformances_lot");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.SupplierId, x.DetectedAt }).HasDatabaseName("ix_nonconformances_supplier");
            entity.HasIndex(x => new { x.TenantId, x.PurchaseOrderId }).HasDatabaseName("ix_nonconformances_purchase_order");
            entity.Property(x => x.NonconformanceNumber).HasMaxLength(64);
            entity.Property(x => x.PurchaseOrderNumber).HasMaxLength(64);
            entity.Property(x => x.SupplierCode).HasMaxLength(32);
            entity.Property(x => x.SupplierName).HasMaxLength(200);
            entity.Property(x => x.QuantityAffected).HasPrecision(18, 6);
            entity.Property(x => x.RemainingQuantity).HasPrecision(18, 6);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.ReasonCode).HasMaxLength(48);
            entity.Property(x => x.Severity).HasMaxLength(16);
            entity.Property(x => x.SourceType).HasMaxLength(32);
            entity.Property(x => x.Containment).HasMaxLength(1024);
            entity.Property(x => x.CorrectionReasonCode).HasMaxLength(48);
            entity.Property(x => x.VoidReason).HasMaxLength(512);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.SampleNumber).HasDefaultValue(1);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<MeasurementEquipment>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique().HasDatabaseName("ix_measurement_equipment_legal_entity_code");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status }).HasDatabaseName("ix_measurement_equipment_scope");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.NextCalibrationDueAt }).HasDatabaseName("ix_measurement_equipment_due");
            entity.HasIndex(x => new { x.TenantId, x.Id }).HasDatabaseName("ix_measurement_equipment_identity");
            entity.Property(x => x.Code).HasMaxLength(64);
            entity.Property(x => x.Name).HasMaxLength(256);
            entity.Property(x => x.SerialNumber).HasMaxLength(128);
            entity.Property(x => x.Location).HasMaxLength(256);
            entity.Property(x => x.Status).HasMaxLength(32);
        });

        modelBuilder.Entity<CalibrationRecord>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.EquipmentId, x.Id }).HasDatabaseName("ix_calibration_records_equipment");
            entity.HasIndex(x => new { x.TenantId, x.Id }).HasDatabaseName("ix_calibration_records_identity");
            entity.Property(x => x.Result).HasMaxLength(16);
            entity.Property(x => x.CertificateReference).HasMaxLength(128);
            entity.Property(x => x.Notes).HasMaxLength(1024);
        });

        modelBuilder.Entity<QualityReasonCode>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique().HasDatabaseName("ix_quality_reason_codes_code");
            entity.HasIndex(x => new { x.TenantId, x.Id }).HasDatabaseName("ix_quality_reason_codes_scope");
            entity.Property(x => x.Code).HasMaxLength(48);
            entity.Property(x => x.Description).HasMaxLength(256);
        });

        modelBuilder.Entity<CertificateOfAnalysis>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number })
                .IsUnique()
                .HasFilter("number IS NOT NULL")
                .HasDatabaseName("ix_certificates_of_analysis_legal_entity_number");
            entity.HasIndex(x => new { x.TenantId, x.InspectionId, x.LotId })
                .IsUnique()
                .HasFilter("status <> 'voided'")
                .HasDatabaseName("ix_certificates_of_analysis_active_scope");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status }).HasDatabaseName("ix_certificates_of_analysis_scope");
            entity.HasIndex(x => new { x.TenantId, x.InspectionId }).HasDatabaseName("ix_certificates_of_analysis_inspection");
            entity.HasIndex(x => new { x.TenantId, x.LotId }).HasDatabaseName("ix_certificates_of_analysis_lot");
            entity.HasIndex(x => new { x.TenantId, x.Id }).HasDatabaseName("ix_certificates_of_analysis_identity");
            entity.Property(x => x.Number).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.VoidReason).HasMaxLength(512);
            entity.Property(x => x.SnapshotJson).HasColumnType("jsonb").IsRequired();
        });

        modelBuilder.Entity<Disposition>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique().HasDatabaseName("ix_dispositions_idempotency");
            entity.HasIndex(x => new { x.TenantId, x.ReversalOfDispositionId })
                .IsUnique()
                .HasFilter("reversal_of_disposition_id IS NOT NULL")
                .HasDatabaseName("ix_dispositions_reversal_of");
            entity.HasIndex(x => new { x.TenantId, x.NonconformanceId, x.DecidedAt }).HasDatabaseName("ix_dispositions_nonconformance");
            entity.Property(x => x.Decision).HasMaxLength(32);
            entity.Property(x => x.TargetStatus).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.ReworkProductionOrderNumber).HasMaxLength(64);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.RequestFingerprint).HasMaxLength(64).HasDefaultValue("");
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
            entity.HasIndex(x => new { x.DispatchedAt, x.OccurredAt });
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<CorrectiveAction>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<InspectionResult>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<MeasurementEquipment>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<CalibrationRecord>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<InspectionPlan>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Inspection>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Nonconformance>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<QualityReasonCode>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<CertificateOfAnalysis>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<InspectionResultAmendment>().HasIndex(x => new { x.TenantId, x.Id });

        SnakeCaseNaming.Apply(modelBuilder);
    }
}
