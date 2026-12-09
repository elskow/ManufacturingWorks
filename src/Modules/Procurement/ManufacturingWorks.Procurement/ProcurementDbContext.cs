using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ManufacturingWorks.Procurement;

public sealed class ProcurementDbContext(DbContextOptions<ProcurementDbContext> options) : DbContext(options)
{
    public DbSet<PurchaseRequisition> PurchaseRequisitions => Set<PurchaseRequisition>();
    public DbSet<PurchaseRequisitionLine> PurchaseRequisitionLines => Set<PurchaseRequisitionLine>();
    public DbSet<Rfq> Rfqs => Set<Rfq>();
    public DbSet<RfqLine> RfqLines => Set<RfqLine>();
    public DbSet<SupplierQuotation> SupplierQuotations => Set<SupplierQuotation>();
    public DbSet<SupplierQuotationLine> SupplierQuotationLines => Set<SupplierQuotationLine>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<PurchaseOrderVersion> PurchaseOrderVersions => Set<PurchaseOrderVersion>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<GoodsReceiptLine> GoodsReceiptLines => Set<GoodsReceiptLine>();
    public DbSet<PurchaseReturn> PurchaseReturns => Set<PurchaseReturn>();
    public DbSet<PurchaseReturnLine> PurchaseReturnLines => Set<PurchaseReturnLine>();
    public DbSet<ApprovalAction> ApprovalActions => Set<ApprovalAction>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("procurement");

        modelBuilder.Entity<PurchaseRequisition>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.CreatedAt });
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Source).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.PeggedDemandRef).HasMaxLength(128);
            entity.Property(x => x.RejectionReason).HasMaxLength(500);
            entity.Property(x => x.EstimatedTotal).HasPrecision(19, 4);
        });

        modelBuilder.Entity<PurchaseRequisitionLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.PurchaseRequisitionId, x.LineNumber }).IsUnique();
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.EstimatedUnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.PeggedDemandRef).HasMaxLength(128);
            entity.HasOne<PurchaseRequisition>().WithMany()
                .HasForeignKey(x => x.PurchaseRequisitionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Rfq>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.Status, x.ResponseDeadline });
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.InvitedSupplierIds).HasColumnType("uuid[]");
        });

        modelBuilder.Entity<RfqLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.RfqId, x.LineNumber }).IsUnique();
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.HasOne<Rfq>().WithMany()
                .HasForeignKey(x => x.RfqId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupplierQuotation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.RfqId, x.SupplierId }).IsUnique();
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.HasOne<Rfq>().WithMany()
                .HasForeignKey(x => x.RfqId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupplierQuotationLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SupplierQuotationId, x.RfqLineId }).IsUnique();
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.PaymentTermsCode).HasMaxLength(32);
            entity.HasOne<SupplierQuotation>().WithMany()
                .HasForeignKey(x => x.SupplierQuotationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseOrder>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.SupplierId, x.CreatedAt });
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.SourceType).HasMaxLength(48);
            entity.Property(x => x.SourceDocumentNumber).HasMaxLength(64);
            entity.Property(x => x.PaymentTermsCode).HasMaxLength(32);
            entity.Property(x => x.OrderedTotal).HasPrecision(19, 4);
        });

        modelBuilder.Entity<PurchaseOrderLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.PurchaseOrderId, x.LineNumber }).IsUnique();
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.PriceSource).HasMaxLength(32);
            entity.Property(x => x.OrderedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.ReceivedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.InvoicedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.CancelledQuantity).HasPrecision(18, 6);
            entity.Property(x => x.WaivedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.HasOne<PurchaseOrder>().WithMany()
                .HasForeignKey(x => x.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseOrderVersion>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.PurchaseOrderId, x.Version }).IsUnique();
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.LinesJson).HasColumnType("jsonb");
            entity.HasOne<PurchaseOrder>().WithMany()
                .HasForeignKey(x => x.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GoodsReceipt>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PurchaseOrderId, x.ReceivedAt });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ReceivedAt });
            entity.Property(x => x.Number).HasMaxLength(64);
            entity.HasOne<PurchaseOrder>().WithMany()
                .HasForeignKey(x => x.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GoodsReceiptLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.GoodsReceiptId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PurchaseOrderLineId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitCost).HasPrecision(19, 4);
            entity.Property(x => x.SerialIds).HasColumnType("uuid[]");
            entity.HasOne<GoodsReceipt>().WithMany()
                .HasForeignKey(x => x.GoodsReceiptId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseReturn>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PurchaseOrderId, x.CreatedAt });
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
        });

        modelBuilder.Entity<PurchaseReturnLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.PurchaseReturnId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PurchaseOrderLineId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.ReasonCode).HasMaxLength(48);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.HasOne<PurchaseReturn>().WithMany()
                .HasForeignKey(x => x.PurchaseReturnId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ApprovalAction>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.EntityType, x.EntityId, x.CreatedAt });
            entity.Property(x => x.EntityType).HasMaxLength(48);
            entity.Property(x => x.Action).HasMaxLength(32);
            entity.Property(x => x.Reason).HasMaxLength(500);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt });
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.Payload).HasColumnType("jsonb");
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<IdempotencyKey>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Operation, x.Key }).IsUnique();
            entity.Property(x => x.Operation).HasMaxLength(48);
            entity.Property(x => x.Key).HasMaxLength(200);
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
