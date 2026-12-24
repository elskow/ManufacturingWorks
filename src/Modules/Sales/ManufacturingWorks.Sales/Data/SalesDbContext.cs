using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ManufacturingWorks.Sales;

public sealed class SalesDbContext(DbContextOptions<SalesDbContext> options) : DbContext(options)
{
    public DbSet<Quotation> Quotations => Set<Quotation>();
    public DbSet<QuotationRevision> QuotationRevisions => Set<QuotationRevision>();
    public DbSet<QuotationRevisionLine> QuotationRevisionLines => Set<QuotationRevisionLine>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<SalesOrderLine> SalesOrderLines => Set<SalesOrderLine>();
    public DbSet<SalesOrderLineReservation> SalesOrderLineReservations => Set<SalesOrderLineReservation>();
    public DbSet<DeliveryRequest> DeliveryRequests => Set<DeliveryRequest>();
    public DbSet<DeliveryRequestLine> DeliveryRequestLines => Set<DeliveryRequestLine>();
    public DbSet<PickTask> PickTasks => Set<PickTask>();
    public DbSet<PickTaskLine> PickTaskLines => Set<PickTaskLine>();
    public DbSet<PackRecord> PackRecords => Set<PackRecord>();
    public DbSet<PackRecordLine> PackRecordLines => Set<PackRecordLine>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<ShipmentPackage> ShipmentPackages => Set<ShipmentPackage>();
    public DbSet<ShipmentEvent> ShipmentEvents => Set<ShipmentEvent>();
    public DbSet<ProofOfDelivery> ProofsOfDelivery => Set<ProofOfDelivery>();
    public DbSet<CustomerInvoiceRequest> CustomerInvoiceRequests => Set<CustomerInvoiceRequest>();
    public DbSet<CustomerInvoiceRequestLine> CustomerInvoiceRequestLines => Set<CustomerInvoiceRequestLine>();
    public DbSet<SalesReturn> SalesReturns => Set<SalesReturn>();
    public DbSet<SalesReturnLine> SalesReturnLines => Set<SalesReturnLine>();
    public DbSet<SalesOrderAmendment> SalesOrderAmendments => Set<SalesOrderAmendment>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<SalesInboxMessage> SalesInboxMessages => Set<SalesInboxMessage>();
    public DbSet<MarketplaceConnector> MarketplaceConnectors => Set<MarketplaceConnector>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("sales");

        modelBuilder.Entity<Quotation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.CustomerId, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.CurrentRevisionId });
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.TotalAmount).HasPrecision(19, 4);
            entity.Property(x => x.RejectionReason).HasMaxLength(500);
        });

        modelBuilder.Entity<QuotationRevision>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.QuotationId, x.RevisionNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.QuotationId });
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.TotalAmount).HasPrecision(19, 4);
            entity.Property(x => x.RejectionReason).HasMaxLength(500);
            entity.HasOne<Quotation>().WithMany()
                .HasForeignKey(x => x.QuotationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<QuotationRevisionLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.RevisionId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.RevisionId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.PriceSource).HasMaxLength(32);
            entity.Property(x => x.PriceListCode).HasMaxLength(32);
            entity.Property(x => x.PriceBreakMinimumQuantity).HasPrecision(18, 6);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.DiscountPercent).HasPrecision(9, 4);
            entity.Property(x => x.AppliedMaxDiscountPercent).HasPrecision(9, 4);
            entity.Property(x => x.LineAmount).HasPrecision(19, 4);
            entity.Property(x => x.DiscountOverrideReason).HasMaxLength(500);
            entity.HasOne<QuotationRevision>().WithMany()
                .HasForeignKey(x => x.RevisionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesOrder>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.CustomerId, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.SourceQuotationId })
                .IsUnique()
                .HasFilter("source_quotation_id IS NOT NULL")
                .HasDatabaseName("ux_sales_orders_source_quotation");
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.CustomerPurchaseOrderNumber).HasMaxLength(64);
            entity.Property(x => x.ShipToName).HasMaxLength(200);
            entity.Property(x => x.ShipToLine1).HasMaxLength(200);
            entity.Property(x => x.ShipToLine2).HasMaxLength(200);
            entity.Property(x => x.ShipToCity).HasMaxLength(120);
            entity.Property(x => x.ShipToPostalCode).HasMaxLength(20);
            entity.Property(x => x.ShipToCountryCode).HasMaxLength(2);
            entity.Property(x => x.ShipToContactName).HasMaxLength(120);
            entity.Property(x => x.ShipToContactEmail).HasMaxLength(254);
            entity.Property(x => x.ShipToContactPhone).HasMaxLength(32);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.TotalAmount).HasPrecision(19, 4);
            entity.Property(x => x.CreditExposure).HasPrecision(19, 4);
            entity.Property(x => x.CreditLimit).HasPrecision(19, 4);
            entity.Property(x => x.CreditDecision).HasMaxLength(32);
            entity.Property(x => x.CreditOverrideReason).HasMaxLength(500);
            entity.Property(x => x.CancellationReason).HasMaxLength(500);
        });

        modelBuilder.Entity<SalesOrderLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ReservationId });
            entity.HasIndex(x => new { x.TenantId, x.SourceQuotationLineId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.PriceSource).HasMaxLength(32);
            entity.Property(x => x.PriceListCode).HasMaxLength(32);
            entity.Property(x => x.PriceBreakMinimumQuantity).HasPrecision(18, 6);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.DiscountOverrideReason).HasMaxLength(500);
            entity.Property(x => x.OrderedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.ReservedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.DeliveredQuantity).HasPrecision(18, 6);
            entity.Property(x => x.InvoicedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.ReturnedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.CancelledQuantity).HasPrecision(18, 6);
            entity.Property(x => x.BackorderQuantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.DiscountPercent).HasPrecision(9, 4);
            entity.Property(x => x.AppliedMaxDiscountPercent).HasPrecision(9, 4);
            entity.Property(x => x.LineAmount).HasPrecision(19, 4);
            entity.Property(x => x.InvoicedAmount).HasPrecision(19, 4);
            entity.HasOne<SalesOrder>().WithMany()
                .HasForeignKey(x => x.SalesOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesOrderLineReservation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ReservationId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderLineId });
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.HasOne<SalesOrderLine>().WithMany()
                .HasForeignKey(x => x.SalesOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DeliveryRequest>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderId, x.Status });
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.CancellationReason).HasMaxLength(500);
            entity.Property(x => x.StockPostingNumber).HasMaxLength(64);
            entity.Property(x => x.InvoiceNumber).HasMaxLength(64);
            entity.Property(x => x.ShipToName).HasMaxLength(200);
            entity.Property(x => x.ShipToLine1).HasMaxLength(200);
            entity.Property(x => x.ShipToLine2).HasMaxLength(200);
            entity.Property(x => x.ShipToCity).HasMaxLength(120);
            entity.Property(x => x.ShipToPostalCode).HasMaxLength(20);
            entity.Property(x => x.ShipToCountryCode).HasMaxLength(2);
            entity.Property(x => x.ShipToContactName).HasMaxLength(120);
            entity.Property(x => x.ShipToContactEmail).HasMaxLength(254);
            entity.Property(x => x.ShipToContactPhone).HasMaxLength(32);
            entity.Property(x => x.ShippingInstructions).HasMaxLength(2000);
            entity.Property(x => x.Carrier).HasMaxLength(128);
            entity.Property(x => x.TrackingNumber).HasMaxLength(128);
            entity.Property(x => x.SpecialHandling).HasMaxLength(500);
            entity.HasOne<SalesOrder>().WithMany()
                .HasForeignKey(x => x.SalesOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DeliveryRequestLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DeliveryRequestId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderLineId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.RequestedQuantity).HasPrecision(18, 6);
            entity.Property(x => x.DeliveredQuantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.DiscountPercent).HasPrecision(9, 4);
            entity.Property(x => x.LineAmount).HasPrecision(19, 4);
            entity.HasOne<DeliveryRequest>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<SalesOrderLine>().WithMany()
                .HasForeignKey(x => x.SalesOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PickTask>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.DeliveryRequestId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.DeliveryRequestId })
                .IsUnique()
                .HasFilter("status IN ('open', 'in_progress')")
                .HasDatabaseName("ux_pick_tasks_active_delivery");
            entity.Property(x => x.Number).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.HasOne<DeliveryRequest>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PickTaskLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.PickTaskId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.DeliveryRequestLineId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.PickedQuantity).HasPrecision(18, 6);
            entity.HasOne<PickTask>().WithMany()
                .HasForeignKey(x => x.PickTaskId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DeliveryRequestLine>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestLineId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PackRecord>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.PackageNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.DeliveryRequestId, x.PackedAt });
            entity.Property(x => x.PackageNumber).HasMaxLength(64);
            entity.Property(x => x.PackageType).HasMaxLength(64);
            entity.Property(x => x.Dimensions).HasMaxLength(128);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.GrossWeight).HasPrecision(18, 6);
            entity.HasOne<DeliveryRequest>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PackRecordLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.PackRecordId });
            entity.HasIndex(x => new { x.TenantId, x.DeliveryRequestLineId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.HasOne<PackRecord>().WithMany()
                .HasForeignKey(x => x.PackRecordId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DeliveryRequestLine>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestLineId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Shipment>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ShipmentNumber })
                .IsUnique()
                .HasDatabaseName("ux_shipments_number");
            entity.HasIndex(x => new { x.TenantId, x.DeliveryRequestId })
                .IsUnique()
                .HasFilter("status <> 'cancelled'")
                .HasDatabaseName("ux_shipments_active_delivery");
            entity.HasIndex(x => new { x.TenantId, x.Carrier, x.TrackingNumber })
                .IsUnique()
                .HasFilter("tracking_number IS NOT NULL AND tracking_number <> ''")
                .HasDatabaseName("ux_shipments_tracking");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.Carrier });
            entity.Property(x => x.ShipmentNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Carrier).HasMaxLength(128);
            entity.Property(x => x.TrackingNumber).HasMaxLength(128);
            entity.HasOne<DeliveryRequest>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ShipmentPackage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ShipmentId });
            entity.HasIndex(x => new { x.TenantId, x.ShipmentId, x.PackRecordId }).IsUnique();
            entity.Property(x => x.PackageNumber).HasMaxLength(64);
            entity.Property(x => x.PackageType).HasMaxLength(64);
            entity.Property(x => x.Dimensions).HasMaxLength(128);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.GrossWeight).HasPrecision(18, 6);
            entity.HasOne<Shipment>().WithMany()
                .HasForeignKey(x => x.ShipmentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PackRecord>().WithMany()
                .HasForeignKey(x => x.PackRecordId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ShipmentEvent>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ShipmentId, x.OccurredAt });
            entity.Property(x => x.Status).HasMaxLength(64);
            entity.Property(x => x.Location).HasMaxLength(200);
            entity.Property(x => x.Description).HasMaxLength(1000);
            entity.HasOne<Shipment>().WithMany()
                .HasForeignKey(x => x.ShipmentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProofOfDelivery>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.ShipmentId })
                .IsUnique()
                .HasDatabaseName("ux_proofs_of_delivery_shipment");
            entity.Property(x => x.RecipientName).HasMaxLength(200);
            entity.Property(x => x.SignatureText).HasMaxLength(2000);
            entity.Property(x => x.Note).HasMaxLength(1000);
            entity.Property(x => x.PhotoReference).HasMaxLength(500);
            entity.Property(x => x.DocumentReference).HasMaxLength(500);
            entity.HasOne<Shipment>().WithMany()
                .HasForeignKey(x => x.ShipmentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerInvoiceRequest>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DeliveryRequestId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderId, x.RequestedAt });
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.PaymentTermsCode).HasMaxLength(32);
            entity.Property(x => x.TaxRegistration).HasMaxLength(64);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200).HasDefaultValue("");
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.FailureCode).HasMaxLength(64);
            entity.Property(x => x.InvoiceNumber).HasMaxLength(64);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.TotalAmount).HasPrecision(19, 4);
            entity.HasOne<DeliveryRequest>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerInvoiceRequestLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.CustomerInvoiceRequestId, x.LineNumber }).IsUnique();
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.Description).HasMaxLength(500);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.LineAmount).HasPrecision(19, 4);
            entity.HasOne<CustomerInvoiceRequest>().WithMany()
                .HasForeignKey(x => x.CustomerInvoiceRequestId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesReturn>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderId, x.Status });
            entity.Property(x => x.DocumentNumber).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.CancellationReason).HasMaxLength(500);
            entity.Property(x => x.StockPostingNumber).HasMaxLength(64);
            entity.Property(x => x.StockStatus).HasMaxLength(32).HasDefaultValue("");
            entity.Property(x => x.DispositionReference).HasMaxLength(128);
            entity.HasOne<DeliveryRequest>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesReturnLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SalesReturnId, x.LineNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderLineId });
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.DiscountPercent).HasPrecision(9, 4);
            entity.Property(x => x.LineAmount).HasPrecision(19, 4);
            entity.Property(x => x.StockStatus).HasMaxLength(32).HasDefaultValue("");
            entity.Property(x => x.DispositionReference).HasMaxLength(128);
            entity.HasOne<SalesReturn>().WithMany()
                .HasForeignKey(x => x.SalesReturnId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DeliveryRequestLine>().WithMany()
                .HasForeignKey(x => x.DeliveryRequestLineId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesOrderAmendment>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderId, x.OrderVersion }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.SalesOrderId, x.CreatedAt });
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.PreviousStatus).HasMaxLength(32);
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.PreviousTotalAmount).HasPrecision(19, 4);
            entity.Property(x => x.TotalAmount).HasPrecision(19, 4);
            entity.Property(x => x.LinesJson).HasColumnType("jsonb");
            entity.HasOne<SalesOrder>().WithMany()
                .HasForeignKey(x => x.SalesOrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IdempotencyKey>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Operation, x.Key }).IsUnique();
            entity.Property(x => x.Operation).HasMaxLength(48);
            entity.Property(x => x.Key).HasMaxLength(200);
            entity.Property(x => x.RequestFingerprint).HasMaxLength(64);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt });
            entity.HasIndex(x => new { x.DispatchedAt, x.OccurredAt });
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.Payload).HasColumnType("jsonb");
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<SalesInboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Module, x.EventId }).IsUnique();
            entity.HasIndex(x => new { x.Module, x.OccurredAt, x.EventId });
            entity.Property(x => x.Module).HasMaxLength(64);
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.FailureCode).HasMaxLength(128);
        });

        modelBuilder.Entity<MarketplaceConnector>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Provider, x.ExternalShopId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Active });
            entity.Property(x => x.Provider).HasMaxLength(32);
            entity.Property(x => x.ExternalShopId).HasMaxLength(80);
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<CustomerInvoiceRequest>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<DeliveryRequest>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<PickTask>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<PackRecord>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Shipment>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<ProofOfDelivery>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Quotation>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<SalesOrder>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<SalesReturn>().HasIndex(x => new { x.TenantId, x.Id });

        SnakeCaseNaming.Apply(modelBuilder);
    }
}
