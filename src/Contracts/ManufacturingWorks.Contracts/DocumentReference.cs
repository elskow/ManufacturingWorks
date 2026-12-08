namespace ManufacturingWorks.Contracts;

public sealed record DocumentReference(string Module, string DocumentType, Guid DocumentId)
{
    public string? DocumentNumber { get; init; }

    public int? Version { get; init; }
}
