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
    Task<CreditExposure> Get(Guid customerId, Guid legalEntityId, CancellationToken cancellationToken);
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
    Guid LegalEntityId,
    Guid CustomerId,
    Guid DeliveryId,
    string DeliveryNumber,
    DateOnly InvoiceDate,
    string Currency,
    string? PaymentTermsCode,
    IReadOnlyList<CustomerInvoiceLine> Lines);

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
    string CorrelationId);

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
