namespace ManufacturingWorks.Accounting;

public sealed record Account
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string AccountType { get; init; } = "";
    public string NormalBalance { get; init; } = "";
    public bool IsControl { get; init; }
    public string? ControlKind { get; init; }
    public bool IsActive { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record FixedAsset
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Category { get; init; }
    public DateOnly AcquisitionDate { get; init; }
    public DateOnly PlacedInServiceDate { get; init; }
    public decimal CostAmount { get; init; }
    public decimal SalvageAmount { get; init; }
    public int UsefulLifeMonths { get; init; }
    public Guid AssetAccountId { get; init; }
    public Guid AccumulatedDepreciationAccountId { get; init; }
    public Guid DepreciationExpenseAccountId { get; init; }
    public string? LocationNote { get; init; }
    public string Status { get; init; } = "";
    public decimal AccumulatedDepreciation { get; init; }
    public DateOnly? LastDepreciatedThrough { get; init; }
    public DateOnly? DisposedAt { get; init; }
    public decimal? DisposalProceeds { get; init; }
}

public sealed record FiscalPeriod
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Year { get; init; }
    public int Month { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset? ClosedAt { get; init; }
    public Guid? ClosedByUserId { get; init; }
    public int Version { get; init; }
}

public sealed record JournalEntry : ITimestampedDocument
{
    public const int DescriptionMaxLength = 512;

    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid FiscalPeriodId { get; init; }
    public string Number { get; init; } = "";
    public DateOnly EntryDate { get; init; }
    public string SourceModule { get; init; } = "";
    public string SourceType { get; init; } = "";
    public Guid SourceId { get; init; }
    public string EventType { get; init; } = "";
    public Guid? SourceDeliveryId { get; init; }
    public Guid? MatchReferenceId { get; init; }
    public string Description { get; init; } = "";
    public string? Reason { get; init; }
    public string Status { get; init; } = "";
    public Guid? ReversalOfEntryId { get; init; }
    public int? PostingRuleVersion { get; init; }
    public string Currency { get; init; } = "";
    public string TransactionCurrency { get; init; } = "";
    public decimal ExchangeRate { get; init; } = 1m;
    public string CorrelationId { get; init; } = "";
    public string? IdempotencyKey { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public Guid? PostedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record JournalLine
{
    public const int DescriptionMaxLength = 256;

    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid JournalEntryId { get; init; }
    public int LineNo { get; init; }
    public Guid AccountId { get; init; }
    public decimal Debit { get; init; }
    public decimal Credit { get; init; }
    public string Currency { get; init; } = "";
    public string? Description { get; init; }
    public string? Dimensions { get; init; }
}

public sealed record PostingRule
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid RuleId { get; init; }
    public int Version { get; init; }
    public Guid LegalEntityId { get; init; }
    public string EventType { get; init; } = "";
    public Guid? DebitAccountId { get; init; }
    public Guid? CreditAccountId { get; init; }
    public Guid? ControlAccountId { get; init; }
    public DateTimeOffset EffectiveFrom { get; init; }
    public DateTimeOffset? SupersededAt { get; init; }
    public bool IsActive { get; init; }
}

public sealed record TaxCode
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public decimal Rate { get; init; }
    public string Kind { get; init; } = "";
    public Guid? AccountId { get; init; }
    public bool Recoverable { get; init; }
    public bool IsInclusive { get; init; }
    public bool IsActive { get; init; }
    public string Jurisdiction { get; init; } = "";
    public string ReportCode { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record TaxTransaction
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid JournalEntryId { get; init; }
    public string TaxCode { get; init; } = "";
    public decimal Rate { get; init; }
    public bool Recoverable { get; init; }
    public string Direction { get; init; } = "";
    public decimal TaxableAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public Guid? AccountId { get; init; }
    public string Jurisdiction { get; init; } = "";
    public string ReportCode { get; init; } = "";
    public Guid SourceLineId { get; init; }
    public int SourceLineNo { get; init; }
    public string SourceDocumentType { get; init; } = "";
    public Guid SourceDocumentId { get; init; }
    public string? SourceReference { get; init; }
    public DateOnly EntryDate { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record SupplierNote : ITimestampedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid SupplierId { get; init; }
    public string Number { get; init; } = "";
    public string Kind { get; init; } = "";
    public Guid CorrectsInvoiceId { get; init; }
    public DateOnly NoteDate { get; init; }
    public string Currency { get; init; } = "";
    public string Reason { get; init; } = "";
    public string Status { get; init; } = "";
    public decimal NetAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
    public Guid? JournalEntryId { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public Guid? PostedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record SupplierNoteLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SupplierNoteId { get; init; }
    public int LineNo { get; init; }
    public Guid? ItemId { get; init; }
    public string Description { get; init; } = "";
    public decimal? Quantity { get; init; }
    public string? Uom { get; init; }
    public decimal? UnitPrice { get; init; }
    public string? TaxCode { get; init; }
    public decimal TaxRate { get; init; }
    public string AccountRole { get; init; } = "";
    public decimal NetAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
}

public sealed record FxRevaluationCarrying
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string DocumentType { get; init; } = "";
    public Guid DocumentId { get; init; }
    public string Currency { get; init; } = "";
    public decimal OpenAmount { get; init; }
    public decimal CarryingBase { get; init; }
    public DateOnly AsOfDate { get; init; }
    public Guid? JournalEntryId { get; init; }
}

public sealed record SupplierInvoice : ITimestampedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid SupplierId { get; init; }
    public string Number { get; init; } = "";
    public string SupplierInvoiceNumber { get; init; } = "";
    public Guid? PurchaseOrderId { get; init; }
    public Guid? GoodsReceiptId { get; init; }
    public Guid? MatchReferenceId { get; init; }
    public DateOnly InvoiceDate { get; init; }
    public DateOnly DueDate { get; init; }
    public string? PaymentTermsCode { get; init; }
    public string Currency { get; init; } = "";
    public string Status { get; init; } = "";
    public decimal NetAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
    public decimal OpenAmount { get; init; }
    public Guid? CorrectsInvoiceId { get; init; }
    public string? OverrideReason { get; init; }
    public Guid? JournalEntryId { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public Guid? PostedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record SupplierInvoiceLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SupplierInvoiceId { get; init; }
    public int LineNo { get; init; }
    public Guid ItemId { get; init; }
    public string? Description { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public decimal NetAmount { get; init; }
    public string TaxCode { get; init; } = "";
    public decimal TaxRate { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
    public string AccountRole { get; init; } = "";
}

public sealed record CustomerInvoice : ITimestampedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid CustomerId { get; init; }
    public string Number { get; init; } = "";
    public Guid DeliveryId { get; init; }
    public string DeliveryNumber { get; init; } = "";
    public DateOnly InvoiceDate { get; init; }
    public DateOnly DueDate { get; init; }
    public string? PaymentTermsCode { get; init; }
    public string? TaxRegistration { get; init; }
    public string Currency { get; init; } = "";
    public string Status { get; init; } = "";
    public decimal NetAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
    public decimal OpenAmount { get; init; }
    public decimal CreditedAmount { get; init; }
    public Guid? CorrectsInvoiceId { get; init; }
    public Guid? JournalEntryId { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public Guid? PostedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record CustomerInvoiceLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid CustomerInvoiceId { get; init; }
    public int LineNo { get; init; }
    public Guid ItemId { get; init; }
    public string? Description { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public decimal NetAmount { get; init; }
    public string TaxCode { get; init; } = "";
    public decimal TaxRate { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
}

public sealed record CustomerCreditNote : ITimestampedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid CustomerId { get; init; }
    public string Number { get; init; } = "";
    public Guid CorrectsInvoiceId { get; init; }
    public DateOnly CreditDate { get; init; }
    public string Currency { get; init; } = "";
    public string Reason { get; init; } = "";
    public string Status { get; init; } = "";
    public decimal NetAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
    public Guid? JournalEntryId { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public Guid? PostedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record CustomerCreditNoteLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid CreditNoteId { get; init; }
    public int LineNo { get; init; }
    public Guid? ItemId { get; init; }
    public string Description { get; init; } = "";
    public decimal? Quantity { get; init; }
    public string? Uom { get; init; }
    public decimal? UnitPrice { get; init; }
    public string? TaxCode { get; init; }
    public decimal NetAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
}

public sealed record TaxInvoice
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid CustomerInvoiceId { get; init; }
    public string CustomerInvoiceNumber { get; init; } = "";
    public Guid CustomerId { get; init; }
    public string Number { get; init; } = "";
    public DateOnly IssueDate { get; init; }
    public string TransactionCode { get; init; } = "01";
    public string Status { get; init; } = "";
    public string Currency { get; init; } = "";
    public string SellerLegalEntityName { get; init; } = "";
    public string? SellerTaxRegistrationNumber { get; init; }
    public string? SellerTaxRegistrationType { get; init; }
    public bool SellerIsVatRegistered { get; init; }
    public string? SellerTaxOfficeCode { get; init; }
    public string? SellerRegisteredAddress { get; init; }
    public string? BuyerName { get; init; }
    public string? BuyerTaxRegistrationNumber { get; init; }
    public string? BuyerTaxRegistrationType { get; init; }
    public decimal NetAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
    public Guid? ReplacesTaxInvoiceId { get; init; }
    public Guid? ReplacedByTaxInvoiceId { get; init; }
    public string? ReplacementReason { get; init; }
    public string? CancellationReason { get; init; }
    public DateTimeOffset? CancelledAt { get; init; }
    public Guid? CancelledByUserId { get; init; }
    public DateTimeOffset? ReplacedAt { get; init; }
    public Guid? ReplacedByUserId { get; init; }
    public Guid IssuedByUserId { get; init; }
    public DateTimeOffset IssuedAt { get; init; }
    public int Version { get; init; }
}

public sealed record TaxInvoiceLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid TaxInvoiceId { get; init; }
    public int LineNo { get; init; }
    public Guid CustomerInvoiceLineId { get; init; }
    public Guid ItemId { get; init; }
    public string? Description { get; init; }
    public decimal Quantity { get; init; }
    public string Uom { get; init; } = "";
    public decimal UnitPrice { get; init; }
    public decimal NetAmount { get; init; }
    public string TaxCode { get; init; } = "";
    public decimal TaxRate { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal GrossAmount { get; init; }
}

public sealed record TaxInvoiceCoretaxSubmission
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid TaxInvoiceId { get; init; }
    public string Provider { get; init; } = "";
    public string Status { get; init; } = "";
    public string PayloadSchema { get; init; } = "";
    public string PayloadJson { get; init; } = "";
    public string? ExternalSubmissionId { get; init; }
    public string? Message { get; init; }
    public Guid RequestedByActorId { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
    public DateTimeOffset? ClaimedAt { get; init; }
    public Guid? ClaimedByActorId { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public int AttemptCount { get; init; }
    public int Version { get; init; }
}

public sealed record SupplierPayment : ITimestampedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid SupplierId { get; init; }
    public string Number { get; init; } = "";
    public string BankAccountCode { get; init; } = "";
    public DateOnly PaymentDate { get; init; }
    public string Currency { get; init; } = "";
    public decimal Amount { get; init; }
    public string? WithholdingTaxCode { get; init; }
    public decimal? WithholdingTaxBase { get; init; }
    public decimal? WithholdingTaxAmount { get; init; }
    public Guid? WithholdingAccountId { get; init; }
    public decimal NetCashAmount => Amount - (WithholdingTaxAmount ?? 0m);
    public string Status { get; init; } = "";
    public Guid? JournalEntryId { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public Guid? PostedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record SupplierPaymentAllocation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SupplierPaymentId { get; init; }
    public Guid SupplierInvoiceId { get; init; }
    public decimal Amount { get; init; }
}

public sealed record CustomerReceipt : ITimestampedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid CustomerId { get; init; }
    public string Number { get; init; } = "";
    public string BankAccountCode { get; init; } = "";
    public DateOnly ValueDate { get; init; }
    public string Currency { get; init; } = "";
    public decimal Amount { get; init; }
    public decimal UnappliedAmount { get; init; }
    public string Status { get; init; } = "";
    public Guid? JournalEntryId { get; init; }
    public DateTimeOffset? PostedAt { get; init; }
    public Guid? PostedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record CustomerReceiptAllocation
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid CustomerReceiptId { get; init; }
    public Guid CustomerInvoiceId { get; init; }
    public decimal Amount { get; init; }
}

public sealed record PaymentProviderSetting
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string Provider { get; init; } = "";
    public string Environment { get; init; } = "";
    public string CredentialsProtected { get; init; } = "";
    public string? ProviderIdentifier { get; init; }
    public string? ProviderAccount { get; init; }
    public int CredentialVersion { get; init; }
    public bool IsActive { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record PaymentInstruction
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid CustomerInvoiceId { get; init; }
    public Guid CustomerId { get; init; }
    public string Number { get; init; } = "";
    public string Reference { get; init; } = "";
    public string Provider { get; init; } = "";
    public string Environment { get; init; } = "";
    public string Method { get; init; } = "";
    public string? BankCode { get; init; }
    public string BankAccountCode { get; init; } = "";
    public string Currency { get; init; } = "";
    public decimal Amount { get; init; }
    public string Status { get; init; } = "";
    public string ProviderToken { get; init; } = "";
    public string RedirectUrl { get; init; } = "";
    public int CredentialVersion { get; init; }
    public string CallbackSecretProtected { get; init; } = "";
    public string? ProviderTransactionId { get; init; }
    public Guid? CustomerReceiptId { get; init; }
    public DateTimeOffset? PaidAt { get; init; }
    public string? FailureReason { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record BankStatement : ITimestampedDocument
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public string BankAccountCode { get; init; } = "";
    public string Currency { get; init; } = "";
    public decimal OpeningBalance { get; init; }
    public decimal ClosingBalance { get; init; }
    public string Status { get; init; } = "";
    public decimal MatchedTotal { get; init; }
    public decimal Difference { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public Guid? ClosedByUserId { get; init; }
    public Guid CreatedByUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int Version { get; init; }
}

public sealed record BankStatementLine
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid BankStatementId { get; init; }
    public int LineNo { get; init; }
    public DateOnly ValueDate { get; init; }
    public string Direction { get; init; } = "";
    public decimal Amount { get; init; }
    public string? Reference { get; init; }
    public string? MatchedDocumentType { get; set; }
    public Guid? MatchedDocumentId { get; set; }
    public bool Reconciled { get; set; }
}

public sealed record ReconciliationDiscrepancy
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public Guid FiscalPeriodId { get; init; }
    public string ControlKind { get; init; } = "";
    public string ControlAccountCode { get; init; } = "";
    public Guid? PartnerId { get; init; }
    public decimal ControlBalance { get; init; }
    public decimal SubledgerBalance { get; init; }
    public decimal Difference { get; init; }
    public string Code { get; init; } = "ACCOUNTING_CONTROL_MISMATCH";
    public Guid RecordedByUserId { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
}

public sealed record IdempotencyKey
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Key { get; init; } = "";
    public string Operation { get; init; } = "";
    public string RequestFingerprint { get; init; } = "";
    public Guid DocumentId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record OutboxMessage : IOutboxMessage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public string CorrelationId { get; set; } = "";
}
