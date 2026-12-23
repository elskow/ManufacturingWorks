namespace ManufacturingWorks.Platform.Integrations;

public sealed record IntegrationInboxMessage
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Source { get; init; } = "";
    public string? ExternalId { get; init; }
    public string? IdempotencyKey { get; init; }
    public string PayloadHash { get; init; } = "";
    public string Payload { get; init; } = "";
    public string Status { get; init; } = IntegrationInboxStatuses.Received;
    public string? ResponseJson { get; init; }
    public string? Error { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
    public DateTimeOffset? ProcessedAt { get; init; }
    public int Version { get; init; } = 1;
}

internal static class IntegrationInboxStatuses
{
    internal const string Received = "received";
    internal const string Processed = "processed";
    internal const string Failed = "failed";

    internal static bool IsKnown(string value) =>
        value is Received or Processed or Failed;
}
