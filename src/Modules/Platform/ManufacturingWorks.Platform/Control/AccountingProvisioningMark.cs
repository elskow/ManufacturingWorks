namespace ManufacturingWorks.Platform.Control;

public sealed record AccountingProvisioningMark
{
    public Guid TenantId { get; init; }
    public Guid LegalEntityId { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
