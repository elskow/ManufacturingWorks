namespace ManufacturingWorks.Platform.Integrations;

public sealed record IntegrationExternalReference
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Module { get; init; } = "";
    public string EntityType { get; init; } = "";
    public Guid EntityId { get; init; }
    public string ExternalSystem { get; init; } = "";
    public string ExternalId { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public int Version { get; init; }
}
