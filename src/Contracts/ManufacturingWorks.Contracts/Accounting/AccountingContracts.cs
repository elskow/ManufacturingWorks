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

public sealed record CreditExposure(decimal Exposure, decimal CreditLimit, string Currency)
{
    public bool Blocked => Exposure > CreditLimit;
}

public interface ICreditExposureReader
{
    Task<CreditExposure> Get(Guid customerId, Guid legalEntityId, CancellationToken cancellationToken);
}
