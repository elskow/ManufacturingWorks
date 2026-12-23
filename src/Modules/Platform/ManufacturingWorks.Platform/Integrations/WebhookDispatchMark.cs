namespace ManufacturingWorks.Platform.Integrations;

public sealed record WebhookDispatchMark
{
    public Guid TenantId { get; init; }
    public string Module { get; init; } = "";
    public Guid EventId { get; init; }
    public string EventType { get; init; } = "";
    public string Outcome { get; init; } = WebhookDispatchOutcome.Evaluated;
    public string? FailureReason { get; init; }
    public DateTimeOffset EvaluatedAt { get; init; }
}

internal static class WebhookDispatchOutcome
{
    internal const string Evaluated = "evaluated";
    internal const string Delivered = "delivered";
    internal const string Existing = "existing";
    internal const string Unmatched = "unmatched";
    internal const string UnknownEvent = "unknown_event";
    internal const string InvalidPayload = "invalid_payload";
    internal const string Failed = "failed";
}
