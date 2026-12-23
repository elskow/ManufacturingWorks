namespace ManufacturingWorks.Platform.Control;

public sealed record ProcessedEvent
{
    public Guid TenantId { get; init; }
    public string Consumer { get; init; } = "";
    public Guid EventId { get; init; }
    public string PayloadHash { get; init; } = "";
    public DateTimeOffset ProcessedAt { get; init; }
}
