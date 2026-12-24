using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;
public sealed record Account(Guid Id, string Code, string Name, Guid LegalEntityId, string Type, string NormalBalance, string? ControlRole, bool Active, int Version);


public sealed record PostingRule(Guid Id, Guid LegalEntityId, string SourceEventType, int ActiveVersion, Guid ActiveVersionId, int Version, string DebitAccountCode, string CreditAccountCode, string? ControlAccountCode, DateTimeOffset EffectiveFrom);

public sealed record PostingEvent(string EventType, string Module, string Label, string Description, string ExampleDocument);

public sealed record PostingRuleVersion(Guid Id, Guid PostingRuleId, int Version, Guid LegalEntityId, string SourceEventType, string DebitAccountCode, string CreditAccountCode, string? ControlAccountCode, bool Active, DateTimeOffset CreatedAt);

public sealed record PostingRuleHistoryVersion(Guid Id, Guid PostingRuleId, int Version, Guid LegalEntityId, string SourceEventType, string DebitAccountCode, string CreditAccountCode, string? ControlAccountCode, bool Active, DateTimeOffset EffectiveFrom, DateTimeOffset? SupersededAt);

public sealed record FiscalPeriod(Guid Id, Guid LegalEntityId, string PeriodMonth, string Status, Guid? ClosedBy, DateTimeOffset? ClosedAt, int Version);

public sealed record CloseCheckItem(string Key, string Label, string Owner, string Status, bool Blocking, int BlockerCount, string Detail);

public sealed record ControlReconciliationRow(string ControlKind, string? ControlAccountCode, Guid? PartnerId, MoneyValue ControlBalance, MoneyValue SubledgerBalance, MoneyValue Difference, string Status, string? Code, MoneyValue? OpenReceiptValue = null, MoneyValue? InvoiceClearing = null);

public sealed record CloseChecklist(Guid FiscalPeriodId, Guid LegalEntityId, string PeriodMonth, string Status, string Currency, DateOnly AsOfDate, bool CanClose, int Version, IReadOnlyList<CloseCheckItem> Checks, IReadOnlyList<ControlReconciliationRow> Reconciliations);

public sealed record ControlReconciliation(Guid LegalEntityId, Guid FiscalPeriodId, string PeriodMonth, string Currency, DateOnly AsOfDate, string Status, IReadOnlyList<ControlReconciliationRow> Rows);

public sealed record JournalEntry(Guid Id, Guid LegalEntityId, Guid FiscalPeriodId, string PeriodMonth, string DocumentNumber, string Status, string EventType, int? PostingRuleVersion, Guid? SourceDeliveryId, Guid? MatchReferenceId, DocumentRef Source, DateOnly EntryDate, string Currency, string? Reason, IReadOnlyList<JournalLine> Lines, MoneyValue TotalDebit, MoneyValue TotalCredit, Guid? ReversesEntryId, string? CorrelationId, DateTimeOffset? PostedAt, string TransactionCurrency, decimal ExchangeRate, string CreatedBy, string? PostedBy, int Version);

public sealed record JournalLine(string AccountCode, MoneyValue Debit, MoneyValue Credit, Dictionary<string, string> Dimensions, string? Description);

public sealed record CustomerInvoiceLine(
    Guid Id,
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    MoneyValue UnitPrice,
    string TaxCode,
    decimal TaxRate,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount);

public sealed record CustomerInvoice(
    Guid Id,
    string DocumentNumber,
    Guid CustomerId,
    Guid LegalEntityId,
    Guid DeliveryId,
    string DeliveryNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string? TaxRegistration,
    string Currency,
    string Status,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount,
    MoneyValue OutstandingAmount,
    Guid? CorrectsInvoiceId,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerInvoiceLine> Lines);

public sealed record PaymentProviderCatalog(
    string InstructionEnvironment,
    IReadOnlyList<PaymentProviderItem> Providers);

public sealed record PaymentProviderItem(
    string Code,
    string Name,
    string Description,
    string CallbackPath,
    string CallbackUrl,
    IReadOnlyList<PaymentProviderCallback> Callbacks,
    IReadOnlyList<PaymentProviderCredentialField> CredentialFields,
    IReadOnlyList<PaymentProviderMethod> Methods);

public sealed record PaymentProviderCallback(
    string Label,
    string Path,
    string Url,
    string Description);

public sealed record PaymentProviderCredentialField(
    string Key,
    string Label,
    string Description,
    bool Secret,
    bool Required,
    int MaxLength,
    bool Multiline);

public sealed record PaymentProviderMethod(
    string Code,
    string Label,
    IReadOnlyList<PaymentProviderBank> Banks);

public sealed record PaymentProviderBank(string Code, string Label);

public sealed record PaymentProviderSetting(
    Guid Id,
    Guid LegalEntityId,
    string Provider,
    string Environment,
    bool IsActive,
    IReadOnlyList<string> ConfiguredFields,
    int CredentialVersion,
    DateTimeOffset UpdatedAt,
    int Version);

public sealed record PaymentInstruction(
    Guid Id,
    string DocumentNumber,
    string Reference,
    Guid CustomerInvoiceId,
    Guid CustomerId,
    Guid LegalEntityId,
    string Provider,
    string Environment,
    int CredentialVersion,
    string Method,
    string? BankCode,
    string Currency,
    MoneyValue Amount,
    string Status,
    string? RedirectUrl,
    string? VirtualAccountNumber,
    Guid? CustomerReceiptId,
    DateTimeOffset? PaidAt,
    DateTimeOffset CreatedAt,
    int Version);

public sealed record CustomerCreditNoteLine(
    Guid Id,
    Guid? ItemId,
    string Description,
    decimal? Quantity,
    string? Uom,
    MoneyValue? UnitPrice,
    string? TaxCode,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount);

public sealed record CustomerCreditNote(
    Guid Id,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid CorrectsInvoiceId,
    DateOnly CreditDate,
    string Currency,
    string Reason,
    string Status,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerCreditNoteLine> Lines);

public sealed record TaxCode(
    Guid Id,
    Guid LegalEntityId,
    string Code,
    decimal Rate,
    string Kind,
    Guid? AccountId,
    bool Recoverable,
    bool IsInclusive,
    bool Active,
    string Jurisdiction,
    string ReportCode,
    int Version);

public sealed record TaxReportScope(
    Guid TenantId,
    IReadOnlyList<Guid> LegalEntityIds,
    string Currency,
    DateTimeOffset AsOf,
    string? Source);

public sealed record TaxReportLine(
    string TaxCode,
    decimal Rate,
    string Direction,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount,
    bool Recoverable,
    int LineCount,
    string Jurisdiction,
    string ReportCode);

public sealed record TaxReport(
    TaxReportScope Scope,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    MoneyValue TotalNet,
    MoneyValue TotalTax,
    MoneyValue TotalGross,
    MoneyValue WithholdingTax,
    string Jurisdiction,
    MoneyValue NetPayable,
    IReadOnlyList<TaxReportLine> Lines);

public sealed record SupplierInvoiceLine(
    Guid Id,
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    MoneyValue UnitPrice,
    string TaxCode,
    decimal TaxRate,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount,
    string AccountRole);

public sealed record SupplierInvoice(
    Guid Id,
    string DocumentNumber,
    Guid SupplierId,
    string SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    Guid? MatchReferenceId,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string Currency,
    string Status,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount,
    MoneyValue OutstandingAmount,
    Guid? CorrectsInvoiceId,
    bool Duplicate,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<SupplierInvoiceLine> Lines);

public sealed record SupplierPaymentAllocation(Guid SupplierInvoiceId, MoneyValue Amount);

public sealed record SupplierPayment(
    Guid Id,
    string DocumentNumber,
    Guid SupplierId,
    Guid LegalEntityId,
    string BankAccountCode,
    DateOnly PaymentDate,
    string Currency,
    string Status,
    MoneyValue PaidAmount,
    string? WithholdingTaxCode,
    MoneyValue? WithholdingTaxBase,
    MoneyValue? WithholdingTaxAmount,
    MoneyValue NetCashAmount,
    Guid? WithholdingAccountId,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<SupplierPaymentAllocation> Allocations);

public sealed record CustomerReceiptAllocation(Guid CustomerInvoiceId, MoneyValue Amount);

public sealed record CustomerReceipt(
    Guid Id,
    string DocumentNumber,
    Guid CustomerId,
    Guid LegalEntityId,
    string BankAccountCode,
    DateOnly ValueDate,
    string Currency,
    string Status,
    MoneyValue ReceivedAmount,
    MoneyValue UnappliedAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerReceiptAllocation> Allocations);

public sealed record BankStatementLine(
    Guid Id,
    DateOnly ValueDate,
    string Direction,
    MoneyValue Amount,
    string? Reference,
    string MatchStatus,
    string? MatchedDocumentType,
    Guid? MatchedDocumentId);

public sealed record SupplierNoteLine(
    Guid Id,
    Guid? ItemId,
    string Description,
    decimal? Quantity,
    string? Uom,
    MoneyValue? UnitPrice,
    string? TaxCode,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount,
    string AccountRole);

public sealed record SupplierNote(
    Guid Id,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid SupplierId,
    string Kind,
    Guid CorrectsInvoiceId,
    DateOnly NoteDate,
    string Currency,
    string Reason,
    string Status,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<SupplierNoteLine> Lines);

public sealed record BankStatement(
    Guid Id,
    Guid LegalEntityId,
    string BankAccountCode,
    string Currency,
    MoneyValue OpeningBalance,
    MoneyValue ClosingBalance,
    string Status,
    MoneyValue MatchedTotal,
    int UnmatchedLineCount,
    IReadOnlyList<BankStatementLine> UnmatchedLines,
    MoneyValue Difference,
    DateTimeOffset? ClosedAt,
    int Version,
    IReadOnlyList<BankStatementLine> Lines);

public sealed record FixedAsset(
    Guid Id,
    string Code,
    string Name,
    string? Category,
    Guid LegalEntityId,
    DateOnly AcquisitionDate,
    DateOnly PlacedInServiceDate,
    MoneyValue CostAmount,
    MoneyValue SalvageAmount,
    int UsefulLifeMonths,
    Guid AssetAccountId,
    Guid AccumulatedDepreciationAccountId,
    Guid DepreciationExpenseAccountId,
    string? LocationNote,
    string Status,
    MoneyValue AccumulatedDepreciation,
    MoneyValue NetBookValue,
    DateOnly? LastDepreciatedThrough,
    DateOnly? DisposedAt,
    MoneyValue? DisposalProceeds,
    int Version);

public sealed record FixedAssetDepreciationLine(Guid AssetId, string Code, MoneyValue Charge, MoneyValue AccumulatedAfter);

public sealed record FixedAssetDepreciationRun(Guid LegalEntityId, string AsOfDate, string BaseCurrency, Guid? JournalEntryId, string? JournalNumber, IReadOnlyList<FixedAssetDepreciationLine> Lines);

public sealed record TaxInvoiceLine(
    Guid Id,
    Guid CustomerInvoiceLineId,
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    MoneyValue UnitPrice,
    string TaxCode,
    decimal TaxRate,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount);

public sealed record TaxInvoice(
    Guid Id,
    string DocumentNumber,
    string Status,
    Guid LegalEntityId,
    Guid CustomerInvoiceId,
    string CustomerInvoiceNumber,
    Guid CustomerId,
    DateOnly IssueDate,
    string TransactionCode,
    string Currency,
    string SellerLegalEntityName,
    string? SellerTaxRegistrationNumber,
    string? SellerTaxRegistrationType,
    bool SellerIsVatRegistered,
    string? SellerTaxOfficeCode,
    string? SellerRegisteredAddress,
    string? BuyerName,
    string? BuyerTaxRegistrationNumber,
    string? BuyerTaxRegistrationType,
    MoneyValue NetAmount,
    MoneyValue TaxAmount,
    MoneyValue GrossAmount,
    Guid? ReplacesTaxInvoiceId,
    Guid? ReplacedByTaxInvoiceId,
    string? ReplacementReason,
    string? CancellationReason,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? ReplacedAt,
    DateTimeOffset IssuedAt,
    Guid IssuedByUserId,
    int Version,
    IReadOnlyList<TaxInvoiceLine> Lines);

