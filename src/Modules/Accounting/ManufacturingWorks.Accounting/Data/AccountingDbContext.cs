using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class AccountingDbContext(DbContextOptions<AccountingDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<FiscalPeriod> FiscalPeriods => Set<FiscalPeriod>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<PostingRule> PostingRules => Set<PostingRule>();
    public DbSet<TaxCode> TaxCodes => Set<TaxCode>();
    public DbSet<TaxTransaction> TaxTransactions => Set<TaxTransaction>();
    public DbSet<SupplierInvoice> SupplierInvoices => Set<SupplierInvoice>();
    public DbSet<FixedAsset> FixedAssets => Set<FixedAsset>();
    public DbSet<FxRevaluationCarrying> FxRevaluationCarryings => Set<FxRevaluationCarrying>();
    public DbSet<SupplierNote> SupplierNotes => Set<SupplierNote>();
    public DbSet<SupplierNoteLine> SupplierNoteLines => Set<SupplierNoteLine>();
    public DbSet<SupplierInvoiceLine> SupplierInvoiceLines => Set<SupplierInvoiceLine>();
    public DbSet<CustomerInvoice> CustomerInvoices => Set<CustomerInvoice>();
    public DbSet<CustomerInvoiceLine> CustomerInvoiceLines => Set<CustomerInvoiceLine>();
    public DbSet<CustomerCreditNote> CustomerCreditNotes => Set<CustomerCreditNote>();
    public DbSet<CustomerCreditNoteLine> CustomerCreditNoteLines => Set<CustomerCreditNoteLine>();
    public DbSet<TaxInvoice> TaxInvoices => Set<TaxInvoice>();
    public DbSet<TaxInvoiceLine> TaxInvoiceLines => Set<TaxInvoiceLine>();
    public DbSet<TaxInvoiceCoretaxSubmission> TaxInvoiceCoretaxSubmissions => Set<TaxInvoiceCoretaxSubmission>();
    public DbSet<SupplierPayment> SupplierPayments => Set<SupplierPayment>();
    public DbSet<SupplierPaymentAllocation> SupplierPaymentAllocations => Set<SupplierPaymentAllocation>();
    public DbSet<CustomerReceipt> CustomerReceipts => Set<CustomerReceipt>();
    public DbSet<CustomerReceiptAllocation> CustomerReceiptAllocations => Set<CustomerReceiptAllocation>();
    public DbSet<PaymentProviderSetting> PaymentProviderSettings => Set<PaymentProviderSetting>();
    public DbSet<PaymentInstruction> PaymentInstructions => Set<PaymentInstruction>();
    public DbSet<BankStatement> BankStatements => Set<BankStatement>();
    public DbSet<BankStatementLine> BankStatementLines => Set<BankStatementLine>();
    public DbSet<ReconciliationDiscrepancy> ReconciliationDiscrepancies => Set<ReconciliationDiscrepancy>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("accounting");

        modelBuilder.Entity<Account>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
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
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.SourceDeliveryId })
                .HasFilter("source_delivery_id IS NOT NULL");
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CreatedAt, x.Id });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.SourceModule).HasMaxLength(48);
            entity.Property(x => x.SourceType).HasMaxLength(64);
            entity.Property(x => x.EventType).HasMaxLength(64);
            entity.Property(x => x.Description).HasMaxLength(JournalEntry.DescriptionMaxLength);
            entity.Property(x => x.Reason).HasMaxLength(512);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(Limits.IdempotencyKeyMaxLength);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<JournalLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.JournalEntryId, x.LineNo }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.AccountId });
            entity.Property(x => x.Debit).HasPrecision(18, 4);
            entity.Property(x => x.Credit).HasPrecision(18, 4);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Description).HasMaxLength(JournalLine.DescriptionMaxLength);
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

        modelBuilder.Entity<TaxCode>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.IsActive });
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Jurisdiction).HasMaxLength(2);
            entity.Property(x => x.ReportCode).HasMaxLength(32);
            entity.Property(x => x.Kind).HasMaxLength(16);
            entity.Property(x => x.Rate).HasPrecision(18, 8);
            entity.Property(x => x.IsInclusive).HasDefaultValue(false);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<TaxTransaction>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.JournalEntryId, x.TaxCode, x.SourceLineId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.EntryDate });
            entity.HasIndex(x => new { x.TenantId, x.SourceDocumentType, x.SourceDocumentId });
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.Jurisdiction).HasMaxLength(2);
            entity.Property(x => x.ReportCode).HasMaxLength(32);
            entity.Property(x => x.Rate).HasPrecision(18, 8);
            entity.Property(x => x.Direction).HasMaxLength(16);
            entity.Property(x => x.TaxableAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.SourceDocumentType).HasMaxLength(32);
            entity.Property(x => x.SourceReference).HasMaxLength(64);
        });

        modelBuilder.Entity<SupplierNote>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.NoteDate });
            entity.HasIndex(x => new { x.TenantId, x.SupplierId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.CorrectsInvoiceId });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.Kind).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Reason).HasMaxLength(512);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<SupplierNoteLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SupplierNoteId, x.LineNo }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId });
            entity.Property(x => x.Description).HasMaxLength(256);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.AccountRole).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.TaxRate).HasPrecision(18, 8);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
        });

        modelBuilder.Entity<FixedAsset>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status });
            entity.Property(x => x.Code).HasMaxLength(32);
            entity.Property(x => x.Name).HasMaxLength(128);
            entity.Property(x => x.Category).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.LocationNote).HasMaxLength(256);
            entity.Property(x => x.CostAmount).HasPrecision(18, 4);
            entity.Property(x => x.SalvageAmount).HasPrecision(18, 4);
            entity.Property(x => x.AccumulatedDepreciation).HasPrecision(18, 4);
            entity.Property(x => x.DisposalProceeds).HasPrecision(18, 4);
        });

        modelBuilder.Entity<FxRevaluationCarrying>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentType, x.DocumentId }).IsUnique();
            entity.Property(x => x.DocumentType).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.OpenAmount).HasPrecision(18, 4);
            entity.Property(x => x.CarryingBase).HasPrecision(18, 4);
        });

        modelBuilder.Entity<SupplierInvoice>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SupplierId, x.SupplierInvoiceNumber }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.InvoiceDate });
            entity.HasIndex(x => new { x.TenantId, x.SupplierId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CreatedAt, x.Id });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.SupplierInvoiceNumber).HasMaxLength(64);
            entity.Property(x => x.PaymentTermsCode).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Status).HasMaxLength(24);
            entity.Property(x => x.OverrideReason).HasMaxLength(512);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
            entity.Property(x => x.OpenAmount).HasPrecision(19, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<SupplierInvoiceLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SupplierInvoiceId, x.LineNo }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId });
            entity.Property(x => x.Description).HasMaxLength(256);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.AccountRole).HasMaxLength(16);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxRate).HasPrecision(18, 8);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
        });

        modelBuilder.Entity<CustomerInvoice>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DeliveryId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.InvoiceDate });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CustomerId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CreatedAt, x.Id });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.DeliveryNumber).HasMaxLength(64);
            entity.Property(x => x.PaymentTermsCode).HasMaxLength(32);
            entity.Property(x => x.TaxRegistration).HasMaxLength(64);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Status).HasMaxLength(24);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
            entity.Property(x => x.OpenAmount).HasPrecision(19, 4);
            entity.Property(x => x.CreditedAmount).HasPrecision(19, 4).HasDefaultValue(0m);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<CustomerCreditNote>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.CreditDate });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CustomerId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.CorrectsInvoiceId });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CreatedAt, x.Id });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Reason).HasMaxLength(512);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<CustomerCreditNoteLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.CreditNoteId, x.LineNo }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId });
            entity.Property(x => x.Description).HasMaxLength(256);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
        });

        modelBuilder.Entity<CustomerInvoiceLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.CustomerInvoiceId, x.LineNo }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId });
            entity.Property(x => x.Description).HasMaxLength(256);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxRate).HasPrecision(18, 8);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
        });

        modelBuilder.Entity<TaxInvoice>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.CustomerInvoiceId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.CustomerInvoiceId })
                .IsUnique()
                .HasFilter("status = 'issued'");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CustomerId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.IssuedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.IssuedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.ReplacesTaxInvoiceId });
            entity.HasIndex(x => new { x.TenantId, x.Id });
            entity.Property(x => x.CustomerInvoiceNumber).HasMaxLength(32);
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.TransactionCode).HasMaxLength(16);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.SellerLegalEntityName).HasMaxLength(128);
            entity.Property(x => x.SellerTaxRegistrationNumber).HasMaxLength(64);
            entity.Property(x => x.SellerTaxRegistrationType).HasMaxLength(16);
            entity.Property(x => x.SellerTaxOfficeCode).HasMaxLength(64);
            entity.Property(x => x.SellerRegisteredAddress).HasMaxLength(512);
            entity.Property(x => x.BuyerName).HasMaxLength(128);
            entity.Property(x => x.BuyerTaxRegistrationNumber).HasMaxLength(64);
            entity.Property(x => x.BuyerTaxRegistrationType).HasMaxLength(16);
            entity.Property(x => x.ReplacementReason).HasMaxLength(512);
            entity.Property(x => x.CancellationReason).HasMaxLength(512);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<TaxInvoiceLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.TaxInvoiceId, x.LineNo }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ItemId });
            entity.Property(x => x.Description).HasMaxLength(256);
            entity.Property(x => x.Uom).HasMaxLength(16);
            entity.Property(x => x.TaxCode).HasMaxLength(32);
            entity.Property(x => x.Quantity).HasPrecision(18, 6);
            entity.Property(x => x.UnitPrice).HasPrecision(19, 4);
            entity.Property(x => x.TaxRate).HasPrecision(18, 8);
            entity.Property(x => x.NetAmount).HasPrecision(19, 4);
            entity.Property(x => x.TaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.GrossAmount).HasPrecision(19, 4);
        });

        modelBuilder.Entity<TaxInvoiceCoretaxSubmission>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.TaxInvoiceId, x.Provider })
                .IsUnique()
                .HasFilter("status IN ('pending', 'submitted', 'accepted')");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.TaxInvoiceId, x.RequestedAt });
            entity.Property(x => x.Provider).HasMaxLength(32);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.PayloadSchema).HasMaxLength(64);
            entity.Property(x => x.PayloadJson).HasColumnType("jsonb");
            entity.Property(x => x.ExternalSubmissionId).HasMaxLength(256);
            entity.Property(x => x.Message).HasMaxLength(1000);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<SupplierPayment>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.PaymentDate });
            entity.HasIndex(x => new { x.TenantId, x.SupplierId });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CreatedAt, x.Id });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.BankAccountCode).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Status).HasMaxLength(24);
            entity.Property(x => x.Amount).HasPrecision(19, 4);
            entity.Property(x => x.WithholdingTaxCode).HasMaxLength(32);
            entity.Property(x => x.WithholdingTaxBase).HasPrecision(19, 4);
            entity.Property(x => x.WithholdingTaxAmount).HasPrecision(19, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<SupplierPaymentAllocation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.SupplierPaymentId, x.SupplierInvoiceId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.SupplierInvoiceId });
            entity.Property(x => x.Amount).HasPrecision(19, 4);
        });

        modelBuilder.Entity<CustomerReceipt>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ValueDate });
            entity.HasIndex(x => new { x.TenantId, x.CustomerId });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CreatedAt, x.Id });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.BankAccountCode).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Status).HasMaxLength(24);
            entity.Property(x => x.Amount).HasPrecision(19, 4);
            entity.Property(x => x.UnappliedAmount).HasPrecision(19, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<CustomerReceiptAllocation>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.CustomerReceiptId, x.CustomerInvoiceId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.CustomerInvoiceId });
            entity.Property(x => x.Amount).HasPrecision(19, 4);
        });

        modelBuilder.Entity<PaymentProviderSetting>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Provider, x.Environment }).IsUnique();
            entity.HasIndex(x => new { x.Provider, x.Environment, x.ProviderIdentifier });
            entity.HasIndex(x => new { x.Provider, x.Environment, x.ProviderAccount });
            entity.Property(x => x.Provider).HasMaxLength(32);
            entity.Property(x => x.Environment).HasMaxLength(16);
            entity.Property(x => x.CredentialsProtected).HasMaxLength(4096);
            entity.Property(x => x.ProviderIdentifier).HasMaxLength(128);
            entity.Property(x => x.ProviderAccount).HasMaxLength(64);
            entity.Property(x => x.CredentialVersion).HasDefaultValue(1);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<PaymentInstruction>(entity =>
        {
            entity.HasIndex(x => x.Reference).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Number }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.CustomerInvoiceId });
            entity.Property(x => x.Number).HasMaxLength(32);
            entity.Property(x => x.Reference).HasMaxLength(64);
            entity.Property(x => x.Provider).HasMaxLength(32);
            entity.Property(x => x.Environment).HasMaxLength(16);
            entity.Property(x => x.Method).HasMaxLength(16);
            entity.Property(x => x.BankCode).HasMaxLength(32);
            entity.Property(x => x.BankAccountCode).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Status).HasMaxLength(24);
            entity.Property(x => x.ProviderToken).HasMaxLength(256);
            entity.Property(x => x.RedirectUrl).HasMaxLength(2048);
            entity.Property(x => x.CredentialVersion).HasDefaultValue(0);
            entity.Property(x => x.CallbackSecretProtected).HasMaxLength(4096);
            entity.Property(x => x.ProviderTransactionId).HasMaxLength(128);
            entity.Property(x => x.FailureReason).HasMaxLength(512);
            entity.Property(x => x.Amount).HasPrecision(19, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<BankStatement>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Status });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.CreatedAt, x.Id });
            entity.Property(x => x.BankAccountCode).HasMaxLength(32);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.OpeningBalance).HasPrecision(19, 4);
            entity.Property(x => x.ClosingBalance).HasPrecision(19, 4);
            entity.Property(x => x.MatchedTotal).HasPrecision(19, 4);
            entity.Property(x => x.Difference).HasPrecision(19, 4);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<BankStatementLine>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.BankStatementId, x.LineNo }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.MatchedDocumentType, x.MatchedDocumentId });
            entity.HasIndex(x => new { x.TenantId, x.Reconciled });
            entity.Property(x => x.Direction).HasMaxLength(8);
            entity.Property(x => x.Reference).HasMaxLength(140);
            entity.Property(x => x.MatchedDocumentType).HasMaxLength(32);
            entity.Property(x => x.Amount).HasPrecision(19, 4);
        });

        modelBuilder.Entity<ReconciliationDiscrepancy>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.FiscalPeriodId });
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.ControlKind, x.RecordedAt });
            entity.Property(x => x.ControlKind).HasMaxLength(32);
            entity.Property(x => x.ControlAccountCode).HasMaxLength(32);
            entity.Property(x => x.Code).HasMaxLength(64);
            entity.Property(x => x.ControlBalance).HasPrecision(19, 4);
            entity.Property(x => x.SubledgerBalance).HasPrecision(19, 4);
            entity.Property(x => x.Difference).HasPrecision(19, 4);
        });

        modelBuilder.Entity<IdempotencyKey>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Key }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.Operation, x.DocumentId });
            entity.Property(x => x.Key).HasMaxLength(200);
            entity.Property(x => x.Operation).HasMaxLength(64);
            entity.Property(x => x.RequestFingerprint).HasMaxLength(64).HasDefaultValue("");
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt });
            entity.HasIndex(x => new { x.DispatchedAt, x.OccurredAt });
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<Account>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<TaxCode>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<TaxTransaction>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<SupplierNote>().HasIndex(x => new { x.TenantId, x.Id });

        SnakeCaseNaming.Apply(modelBuilder);
    }
}
