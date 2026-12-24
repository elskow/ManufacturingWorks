namespace ManufacturingWorks.Contracts.Accounting;

public sealed record PostingAmount(string Code, decimal Amount, string? TaxCode = null);

public sealed record PostingRequest(
    string IdempotencyKey,
    Guid TenantId,
    Guid ActorUserId,
    Guid LegalEntityId,
    DocumentReference Source,
    string EventType,
    DateOnly EffectiveDate,
    string Currency,
    IReadOnlyList<PostingAmount> Amounts,
    IReadOnlyDictionary<string, string>? Dimensions = null,
    string? CorrelationId = null);

public sealed record PostingResult(Guid JournalEntryId, string DocumentNumber);

public interface IAccountingPeriodLock : IAsyncDisposable
{
}

public interface IAccountingPosting
{
    Task<PostingResult> Post(PostingRequest request, CancellationToken cancellationToken);

    Task<IAccountingPeriodLock> LockPeriod(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset effectiveAt,
        CancellationToken cancellationToken);
}

public sealed record CreditExposure(decimal Exposure, decimal CreditLimit, string Currency, bool CustomerInactive = false)
{
    public bool Blocked => Exposure > CreditLimit;
}

public interface ICreditExposureReader
{
    Task<CreditExposure> Get(Guid tenantId, Guid customerId, Guid legalEntityId, CancellationToken cancellationToken);
}

public sealed record SupplierInvoiceMatchLineSource(
    Guid ItemId,
    decimal Quantity,
    decimal? UnitPrice,
    string? Uom,
    Guid LineId);

public sealed record SupplierInvoiceForMatching(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid SupplierId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    string Currency,
    DateOnly InvoiceDate,
    IReadOnlyList<SupplierInvoiceMatchLineSource> Lines);

public interface ISupplierInvoiceReader
{
    Task<SupplierInvoiceForMatching?> GetForMatching(Guid tenantId, Guid supplierInvoiceId, CancellationToken cancellationToken);
}

public sealed record CustomerInvoiceLine(
    Guid ItemId,
    decimal Quantity,
    string Uom,
    decimal UnitPrice,
    string? TaxCode = null,
    string? Description = null);

public sealed record CustomerInvoiceRequest(
    string IdempotencyKey,
    Guid TenantId,
    Guid ActorUserId,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid DeliveryId,
    string DeliveryNumber,
    DateOnly InvoiceDate,
    string Currency,
    string? PaymentTermsCode,
    IReadOnlyList<CustomerInvoiceLine> Lines,
    string? TaxRegistration = null);

public sealed record CustomerInvoiceResult(
    Guid InvoiceId,
    string Number,
    decimal NetAmount,
    decimal TaxAmount,
    decimal TotalAmount,
    string Currency);

public interface ICustomerInvoicing
{
    Task<CustomerInvoiceResult> RequestInvoice(CustomerInvoiceRequest request, CancellationToken cancellationToken);
}

public sealed record PurchaseReturnCreditRequest(
    string IdempotencyKey,
    Guid TenantId,
    Guid ActorUserId,
    Guid LegalEntityId,
    Guid SupplierId,
    Guid? PurchaseOrderId,
    Guid PurchaseReturnId,
    Guid ItemId,
    decimal Quantity,
    string Uom,
    decimal FallbackUnitPrice,
    string? TaxCode,
    string Currency,
    DateOnly CreditDate,
    string Reason,
    string CorrelationId,
    decimal? InventoryValue = null);

public sealed record PurchaseReturnCreditResult(Guid JournalEntryId, string DocumentNumber);

public interface IPurchaseReturnCrediting
{
    Task<PurchaseReturnCreditResult> CreditReturn(PurchaseReturnCreditRequest request, CancellationToken cancellationToken);
}

public sealed record CustomerReturnCreditLine(Guid ItemId, decimal Quantity, string? Uom);

public sealed record CustomerReturnCreditRequest(
    string IdempotencyKey,
    Guid TenantId,
    Guid ActorUserId,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid DeliveryId,
    Guid SalesReturnId,
    string SalesReturnNumber,
    IReadOnlyList<CustomerReturnCreditLine> Lines,
    string Currency,
    DateOnly CreditDate,
    string Reason,
    string CorrelationId);

public sealed record CustomerReturnCreditResult(Guid? CreditNoteId, string? DocumentNumber);

public interface ICustomerReturnCrediting
{
    Task<CustomerReturnCreditResult> CreditReturn(CustomerReturnCreditRequest request, CancellationToken cancellationToken);
}

public sealed record TenantAccountingProvisionRequest(
    Guid TenantId,
    Guid LegalEntityId,
    string BaseCurrency,
    string TimeZone,
    DateOnly ProvisionDate,
    Guid ActorUserId);

public interface ITenantAccountingProvisioning
{
    Task Provision(TenantAccountingProvisionRequest request, CancellationToken cancellationToken);
}

public sealed record TaxCodeSnapshot(
    Guid Id,
    Guid LegalEntityId,
    string Code,
    decimal Rate,
    string Kind,
    bool Recoverable,
    bool IsActive,
    bool IsInclusive = false,
    Guid? AccountId = null);

public interface ITaxCodeDirectory
{
    Task<TaxCodeSnapshot?> Find(
        Guid tenantId,
        Guid legalEntityId,
        string code,
        CancellationToken cancellationToken);
}

public interface ITaxCodeUsageReader
{
    Task<bool> HasActiveReferenceAsync(
        Guid tenantId,
        Guid legalEntityId,
        string code,
        CancellationToken cancellationToken);
}

public sealed record TrialBalanceQuery(
    Guid TenantId,
    Guid LegalEntityId,
    DateOnly From,
    DateOnly To,
    string Currency);

public sealed record AccountingReportLine(
    Guid AccountId,
    string AccountCode,
    string AccountName,
    string AccountType,
    string NormalBalance,
    string? ControlKind,
    decimal Debit,
    decimal Credit,
    decimal Balance,
    decimal Amount,
    bool Excluded,
    string? ExclusionReason);

public sealed record TrialBalanceResult(
    Guid LegalEntityId,
    DateOnly From,
    DateOnly To,
    string Currency,
    IReadOnlyList<AccountingReportLine> Lines,
    decimal TotalDebit,
    decimal TotalCredit);

public sealed record FinancialStatementQuery(
    Guid TenantId,
    Guid LegalEntityId,
    string Statement,
    DateOnly From,
    DateOnly To,
    string Currency);

public sealed record AccountingReportSection(string Section, decimal Amount);

public sealed record FinancialStatementResult(
    Guid LegalEntityId,
    string Statement,
    DateOnly From,
    DateOnly To,
    string Basis,
    string Currency,
    IReadOnlyList<AccountingReportLine> Lines,
    IReadOnlyList<AccountingReportSection> Sections,
    decimal TotalDebit,
    decimal TotalCredit,
    decimal? NetAmount);

public sealed record ControlBalancesQuery(
    Guid TenantId,
    Guid LegalEntityId,
    DateOnly AsOfDate,
    string Currency,
    IReadOnlyCollection<string>? ControlKinds = null);

public sealed record ControlBalance(
    Guid AccountId,
    string AccountCode,
    string AccountName,
    string NormalBalance,
    string ControlKind,
    decimal Balance);

public sealed record ControlBalancesResult(
    Guid LegalEntityId,
    DateOnly AsOfDate,
    string Currency,
    IReadOnlyList<ControlBalance> Rows);

public sealed record ArOpenItemsQuery(
    Guid TenantId,
    Guid LegalEntityId,
    DateOnly AsOfDate,
    DateOnly? InvoiceDateTo,
    string Currency);

public sealed record ArOpenItem(
    Guid LegalEntityId,
    Guid CustomerInvoiceId,
    Guid CustomerId,
    string DocumentNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string Currency,
    string Status,
    int DaysOverdue,
    decimal GrossAmount,
    decimal OpenAmount);

public sealed record ArOpenItemsResult(
    Guid LegalEntityId,
    DateOnly AsOfDate,
    string Currency,
    IReadOnlyList<ArOpenItem> Items);

public sealed record ApOpenItemsQuery(
    Guid TenantId,
    Guid LegalEntityId,
    DateOnly AsOfDate,
    DateOnly? InvoiceDateTo,
    string Currency);

public sealed record ApOpenItem(
    Guid LegalEntityId,
    Guid SupplierInvoiceId,
    Guid SupplierId,
    string DocumentNumber,
    string SupplierInvoiceNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string Currency,
    string Status,
    int DaysOverdue,
    decimal GrossAmount,
    decimal OpenAmount);

public sealed record ApOpenItemsResult(
    Guid LegalEntityId,
    DateOnly AsOfDate,
    string Currency,
    IReadOnlyList<ApOpenItem> Items);

public sealed record IntercompanySummaryQuery(
    Guid TenantId,
    Guid LegalEntityId,
    DateOnly AsOfDate,
    string Currency);

public sealed record IntercompanySummaryItem(
    Guid PartnerId,
    Guid CounterpartLegalEntityId,
    string Currency,
    decimal InvoicedSalesAmount,
    decimal OpenReceivableAmount,
    decimal InvoicedPurchasesAmount,
    decimal OpenPayableAmount);

public sealed record IntercompanySummaryResult(
    Guid LegalEntityId,
    DateOnly AsOfDate,
    string Currency,
    IReadOnlyList<IntercompanySummaryItem> Items);

public interface IAccountingReporting
{
    Task<TrialBalanceResult> GetTrialBalance(TrialBalanceQuery query, CancellationToken cancellationToken);

    Task<FinancialStatementResult> GetFinancialStatement(FinancialStatementQuery query, CancellationToken cancellationToken);

    Task<ControlBalancesResult> GetControlBalances(ControlBalancesQuery query, CancellationToken cancellationToken);

    Task<ArOpenItemsResult> GetArOpenItems(ArOpenItemsQuery query, CancellationToken cancellationToken);
    Task<ApOpenItemsResult> GetApOpenItems(ApOpenItemsQuery query, CancellationToken cancellationToken);
    Task<IntercompanySummaryResult> GetIntercompanySummary(IntercompanySummaryQuery query, CancellationToken cancellationToken);
}
