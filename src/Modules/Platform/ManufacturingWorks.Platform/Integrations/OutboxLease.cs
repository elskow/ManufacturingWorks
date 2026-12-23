namespace ManufacturingWorks.Platform.Integrations;

public sealed record OutboxLease
{
    public Guid TenantId { get; init; }
    public string Module { get; init; } = "";
    public Guid EventId { get; init; }
    public string Owner { get; init; } = "";
    public DateTimeOffset LeasedAt { get; init; }
    public DateTimeOffset LeaseUntil { get; init; }
}
