namespace ManufacturingWorks.Platform.Integrations;

public sealed record WebhookDispatchMark
{
    public Guid TenantId { get; init; }
    public string Module { get; init; } = "";
    public Guid EventId { get; init; }
    public string EventType { get; init; } = "";
    public DateTimeOffset EvaluatedAt { get; init; }
}
