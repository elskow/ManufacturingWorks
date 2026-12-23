namespace ManufacturingWorks.Platform.Integrations;

public sealed record WebhookDelivery
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid SubscriptionId { get; init; }
    public string Module { get; init; } = "";
    public Guid EventId { get; init; }
    public string EventType { get; init; } = "";
    public string Payload { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public string CorrelationId { get; init; } = "";
    public string Status { get; init; } = WebhookDeliveryStatus.Pending;
    public int Attempts { get; init; }
    public DateTimeOffset? NextAttemptAt { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    public int? ResponseStatus { get; init; }
    public string? LastError { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public Guid? ReplayOfDeliveryId { get; init; }
    public bool Sandbox { get; init; }
}

internal static class WebhookDeliveryStatus
{
    internal const string Pending = "pending";
    internal const string Succeeded = "succeeded";
    internal const string Failed = "failed";

    internal static bool IsKnown(string value) =>
        value is Pending or Succeeded or Failed;
}
