using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ManufacturingWorks.Manufacturing;

public sealed class ManufacturingDbContext(DbContextOptions<ManufacturingDbContext> options) : DbContext(options)
{
    public DbSet<ProductionDefinition> ProductionDefinitions => Set<ProductionDefinition>();
    public DbSet<ProductionDefinitionRevision> ProductionDefinitionRevisions => Set<ProductionDefinitionRevision>();
    public DbSet<BomLine> BomLines => Set<BomLine>();
    public DbSet<RoutingOperation> RoutingOperations => Set<RoutingOperation>();
    public DbSet<WorkCenter> WorkCenters => Set<WorkCenter>();
    public DbSet<WorkCenterCalendarDay> WorkCenterCalendarDays => Set<WorkCenterCalendarDay>();
    public DbSet<WorkCenterCalendarException> WorkCenterCalendarExceptions => Set<WorkCenterCalendarException>();
    public DbSet<WorkCenterRate> WorkCenterRates => Set<WorkCenterRate>();
    public DbSet<ProductionOrder> ProductionOrders => Set<ProductionOrder>();
    public DbSet<ProductionOrderMaterial> ProductionOrderMaterials => Set<ProductionOrderMaterial>();
    public DbSet<ProductionOrderOperation> ProductionOrderOperations => Set<ProductionOrderOperation>();
    public DbSet<ProductionReport> ProductionReports => Set<ProductionReport>();
    public DbSet<ProductionReportConsumption> ProductionReportConsumptions => Set<ProductionReportConsumption>();
    public DbSet<ProductionReportOutput> ProductionReportOutputs => Set<ProductionReportOutput>();
    public DbSet<ProductionReportReversal> ProductionReportReversals => Set<ProductionReportReversal>();
    public DbSet<MaterialReturn> MaterialReturns => Set<MaterialReturn>();
    public DbSet<MaterialReturnLine> MaterialReturnLines => Set<MaterialReturnLine>();
    public DbSet<ScrapRecord> ScrapRecords => Set<ScrapRecord>();
    public DbSet<MaterialPlan> MaterialPlans => Set<MaterialPlan>();
    public DbSet<MaterialPlanLine> MaterialPlanLines => Set<MaterialPlanLine>();
    public DbSet<PlannedOrder> PlannedOrders => Set<PlannedOrder>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("manufacturing");

        modelBuilder.Entity<ProductionDefinition>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.FacilityId, x.ProductionModel, x.ItemId })
                .IsUnique()
                .HasDatabaseName("ux_production_definitions_scope");
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(128);
            entity.Property(x => x.ProductionModel).HasMaxLength(16);
            entity.Property(x => x.Status).HasMaxLength(16);
        });

        modelBuilder.Entity<ProductionDefinitionRevision>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DefinitionId, x.RevisionCode }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.DefinitionId })
                .IsUnique()
                .HasFilter("status = 'active'");
            entity.Property(x => x.RevisionCode).HasMaxLength(32);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.HasOne<ProductionDefinition>().WithMany()
                .HasForeignKey(x => x.DefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BomLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.RevisionId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId });
            entity.Property(x => x.LineType).HasMaxLength(16);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.IssuePolicy).HasMaxLength(16);
            entity.Property(x => x.OutputType).HasMaxLength(16);
            entity.Property(x => x.QuantityPerParent).HasPrecision(18, 6);
            entity.Property(x => x.ScrapFactor).HasPrecision(9, 4);
            entity.Property(x => x.PlannedYieldPercentage).HasPrecision(9, 4);
            entity.Property(x => x.AllocationPercentage).HasPrecision(9, 6);
            entity.HasOne<ProductionDefinitionRevision>().WithMany()
                .HasForeignKey(x => x.RevisionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RoutingOperation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.RevisionId, x.Sequence }).IsUnique();
            entity.Property(x => x.Instructions).HasMaxLength(2000);
            entity.Property(x => x.RunTimeMinutesPerUnit).HasPrecision(18, 4);
            entity.HasOne<ProductionDefinitionRevision>().WithMany()
                .HasForeignKey(x => x.RevisionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WorkCenter>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.FacilityId });
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(128);
            entity.Property(x => x.Status).HasMaxLength(16);
        });

        modelBuilder.Entity<WorkCenterCalendarDay>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.WorkCenterId, x.DayOfWeek }).IsUnique();
            entity.Property(x => x.CapacityMinutes).HasPrecision(18, 4);
        });

        modelBuilder.Entity<WorkCenterCalendarException>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.WorkCenterId, x.Date }).IsUnique();
            entity.Property(x => x.CapacityMinutes).HasPrecision(18, 4);
            entity.Property(x => x.Note).HasMaxLength(128);
        });

        modelBuilder.Entity<WorkCenterRate>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.WorkCenterId, x.EffectiveFrom });
            entity.Property(x => x.LaborRatePerHour).HasPrecision(18, 8);
            entity.Property(x => x.MachineRatePerHour).HasPrecision(18, 8);
            entity.Property(x => x.OverheadPercentage).HasPrecision(9, 4);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.HasOne<WorkCenter>().WithMany()
                .HasForeignKey(x => x.WorkCenterId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductionOrder>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.OrderNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.OutputItemId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.MaterialPlanId });
            entity.HasIndex(x => new { x.TenantId, x.SourceNonconformanceId });
            entity.Property(x => x.OrderNumber).HasMaxLength(64);
            entity.Property(x => x.SourceNonconformanceNumber).HasMaxLength(64);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.ProductionModel).HasMaxLength(16);
            entity.Property(x => x.RevisionCode).HasMaxLength(32);
            entity.Property(x => x.DefinitionSnapshot).HasColumnType("jsonb");
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.CancellationReason).HasMaxLength(500);
            entity.Property(x => x.HoldReason).HasMaxLength(500);
            entity.Property(x => x.ReworkOperationSequences).HasColumnType("integer[]");
            entity.Property(x => x.Currency).HasMaxLength(3);

            entity.Property(x => x.PostingReference).HasMaxLength(64);
            entity.Property(x => x.PlannedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.OutputQuantity).HasPrecision(18, 6);
            entity.Property(x => x.ScrapQuantity).HasPrecision(18, 6);
            entity.Property(x => x.LossQuantity).HasPrecision(18, 6);
            entity.Property(x => x.Yield).HasPrecision(9, 4);
            entity.Property(x => x.MaterialValue).HasPrecision(19, 4);
            entity.Property(x => x.LaborValue).HasPrecision(19, 4);
            entity.Property(x => x.MachineValue).HasPrecision(19, 4);
            entity.Property(x => x.OverheadValue).HasPrecision(19, 4);
            entity.Property(x => x.WipValue).HasPrecision(19, 4);
            entity.Property(x => x.VarianceValue).HasPrecision(19, 4);
        });

        modelBuilder.Entity<ProductionOrderMaterial>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.IssuePolicy).HasMaxLength(16);
            entity.Property(x => x.RequiredQuantity).HasPrecision(18, 6);
            entity.Property(x => x.IssuedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.ConsumedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.OverConsumedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.ScrapFactor).HasPrecision(9, 4);
            entity.HasIndex(x => new { x.TenantId, x.ReservationId });
            entity.HasOne<ProductionOrder>().WithMany()
                .HasForeignKey(x => x.ProductionOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductionOrderOperation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId, x.Sequence }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.WorkCenterId });
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.RunTimeMinutesPerUnit).HasPrecision(18, 4);
            entity.Property(x => x.PlannedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.StartedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.CompletedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.RejectedQuantity).HasPrecision(18, 6);
            entity.HasOne<ProductionOrder>().WithMany()
                .HasForeignKey(x => x.ProductionOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductionReport>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId, x.ReportedAt });
            entity.HasIndex(x => new { x.TenantId, x.ReportType, x.ReportedAt });
            entity.Property(x => x.ReportType).HasMaxLength(32);
            entity.Property(x => x.ReportNumber).HasMaxLength(64);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.StartedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.CompletedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.RejectedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.LaborMinutes).HasPrecision(18, 4);
            entity.Property(x => x.MachineMinutes).HasPrecision(18, 4);
            entity.Property(x => x.LaborRatePerHour).HasPrecision(18, 8);
            entity.Property(x => x.MachineRatePerHour).HasPrecision(18, 8);
            entity.Property(x => x.OverheadPercentage).HasPrecision(9, 4);
            entity.Property(x => x.MovementValue).HasPrecision(19, 4);
            entity.Property(x => x.ConsumptionValue).HasPrecision(19, 4);
            entity.HasOne<ProductionOrder>().WithMany()
                .HasForeignKey(x => x.ProductionOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductionReportConsumption>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ReportId, x.MaterialLineId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId });
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId, x.ReportId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.OverrideReason).HasMaxLength(200);
            entity.Property(x => x.MovementReference).HasMaxLength(64);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.MovementQuantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitCost).HasPrecision(18, 8);
            entity.Property(x => x.PlannedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.OverConsumptionQuantity).HasPrecision(18, 6);
            entity.HasOne<ProductionReport>().WithMany()
                .HasForeignKey(x => x.ReportId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductionReportOutput>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ReportId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId });
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId, x.ReportId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.QualityStatus).HasMaxLength(32);
            entity.Property(x => x.MovementReference).HasMaxLength(64);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitCost).HasPrecision(18, 8);
            entity.Property(x => x.PlannedOutputPercentage).HasPrecision(9, 4);
            entity.Property(x => x.YieldPercentage).HasPrecision(9, 4);
            entity.HasOne<ProductionReport>().WithMany()
                .HasForeignKey(x => x.ReportId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductionReportReversal>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.OriginalReportId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId, x.CreatedAt });
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.ReversalMovementReference).HasMaxLength(256);
            entity.Property(x => x.Version).HasDefaultValue(1);
            entity.HasOne<ProductionReport>().WithMany()
                .HasForeignKey(x => x.OriginalReportId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ProductionOrder>().WithMany()
                .HasForeignKey(x => x.ProductionOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MaterialReturn>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ReturnNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId, x.CreatedAt });
            entity.Property(x => x.ReturnNumber).HasMaxLength(64);
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.MovementReference).HasMaxLength(256);
            entity.Property(x => x.Version).HasDefaultValue(1);
            entity.HasOne<ProductionOrder>().WithMany()
                .HasForeignKey(x => x.ProductionOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MaterialReturnLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.MaterialReturnId });
            entity.HasIndex(x => new { x.TenantId, x.MaterialLineId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.BaseUom).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.BaseQuantity).HasPrecision(18, 6);
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.HasOne<MaterialReturn>().WithMany()
                .HasForeignKey(x => x.MaterialReturnId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ScrapRecord>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId, x.CreatedAt });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Kind).HasMaxLength(16);
            entity.Property(x => x.ReasonCode).HasMaxLength(48);
            entity.Property(x => x.Note).HasMaxLength(200);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.HasOne<ProductionReport>().WithMany()
                .HasForeignKey(x => x.ReportId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MaterialPlan>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.RunKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.StartedAt });
            entity.Property(x => x.RunKey).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.PurchaseSuggestionStatus).HasMaxLength(16).HasDefaultValue("completed");
            entity.Property(x => x.PurchaseSuggestionFailureCode).HasMaxLength(64);
            entity.Property(x => x.PurchaseSuggestionFailureMessage).HasMaxLength(500);
            entity.Property(x => x.WarningCodes).HasColumnType("text[]");
        });

        modelBuilder.Entity<MaterialPlanLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.PlanId, x.ItemId, x.BucketStart }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId, x.NeedDate });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Action).HasMaxLength(16);
            entity.Property(x => x.SourceReference).HasMaxLength(128);
            entity.Property(x => x.DemandQuantity).HasPrecision(18, 6);
            entity.Property(x => x.SupplyQuantity).HasPrecision(18, 6);
            entity.Property(x => x.NetRequirement).HasPrecision(18, 6);
            entity.Property(x => x.DemandPegs).HasColumnType("text[]");
            entity.Property(x => x.SupplyPegs).HasColumnType("text[]");
            entity.HasIndex(x => new { x.TenantId, x.PlannedOrderId });
            entity.HasOne<MaterialPlan>().WithMany()
                .HasForeignKey(x => x.PlanId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PlannedOrder>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.MaterialPlanId });
            entity.HasIndex(x => new { x.TenantId, x.MaterialPlanId, x.ItemId });
            entity.HasIndex(x => new { x.TenantId, x.Status, x.NeedDate });
            entity.HasIndex(x => new { x.TenantId, x.ProductionOrderId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.PeggedDemandDocument).HasMaxLength(128);
            entity.Property(x => x.Action).HasMaxLength(16);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.ProductionModel).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.HasOne<MaterialPlan>().WithMany()
                .HasForeignKey(x => x.MaterialPlanId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt });
            entity.HasIndex(x => new { x.DispatchedAt, x.OccurredAt });
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.Payload).HasColumnType("jsonb");
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<IdempotencyKey>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Operation, x.Key }).IsUnique();
            entity.Property(x => x.Operation).HasMaxLength(48);
            entity.Property(x => x.Key).HasMaxLength(200);
            entity.Property(x => x.RequestFingerprint).HasMaxLength(64).HasDefaultValue("");
        });

        modelBuilder.Entity<ProductionDefinition>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<ProductionOrder>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<WorkCenter>().HasIndex(x => new { x.TenantId, x.Id });

        SnakeCaseNaming.Apply(modelBuilder);
    }
}
