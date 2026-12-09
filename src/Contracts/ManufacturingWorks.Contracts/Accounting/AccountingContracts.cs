namespace ManufacturingWorks.Contracts.Accounting;

public sealed record PostingAmount(string Code, decimal Amount, string? TaxCode = null);

public sealed record PostingRequest(
    string IdempotencyKey,
    Guid LegalEntityId,
    DocumentReference Source,
    string EventType,
    DateOnly EffectiveDate,
    string Currency,
    IReadOnlyList<PostingAmount> Amounts,
    IReadOnlyDictionary<string, string>? Dimensions = null);

public sealed record PostingResult(Guid JournalEntryId, string DocumentNumber);

public interface IAccountingPosting
{
    Task<PostingResult> Post(PostingRequest request, CancellationToken cancellationToken);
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
