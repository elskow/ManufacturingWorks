namespace ManufacturingWorks.Platform.Integrations;

public sealed record WebhookSubscription
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string Secret { get; init; } = "";
    public string[] EventTypes { get; init; } = [];
    public bool Active { get; init; } = true;
    public int Version { get; init; } = 1;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public DateTimeOffset? LastFailureAt { get; init; }
}
