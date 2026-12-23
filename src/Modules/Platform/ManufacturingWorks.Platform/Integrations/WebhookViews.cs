namespace ManufacturingWorks.Platform.Integrations;

public sealed record WebhookSubscriptionView(
    Guid Id,
    int Version,
    string Name,
    string Url,
    string[] EventTypes,
    bool Active,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastFailureAt,
    int PendingDeliveries,
    int FailedDeliveries)
{
    internal static WebhookSubscriptionView From(
        WebhookSubscription subscription,
        int pendingDeliveries,
        int failedDeliveries) => new(
        subscription.Id,
        subscription.Version,
        subscription.Name,
        subscription.Url,
        subscription.EventTypes,
        subscription.Active,
        subscription.CreatedAt,
        subscription.UpdatedAt,
        subscription.LastSuccessAt,
        subscription.LastFailureAt,
        pendingDeliveries,
        failedDeliveries);
}

public sealed record WebhookCreatedView(WebhookSubscriptionView Subscription, string Secret);

public sealed record WebhookSecretView(string Secret);

public sealed record WebhookDeliveryView(
    Guid Id,
    Guid SubscriptionId,
    string Module,
    Guid EventId,
    string EventType,
    string Status,
    int Attempts,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset? LastAttemptAt,
    int? ResponseStatus,
    string? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    Guid? ReplayOfDeliveryId,
    bool Sandbox)
{
    internal static WebhookDeliveryView From(WebhookDelivery delivery) => new(
        delivery.Id,
        delivery.SubscriptionId,
        delivery.Module,
        delivery.EventId,
        delivery.EventType,
        delivery.Status,
        delivery.Attempts,
        delivery.NextAttemptAt,
        delivery.LastAttemptAt,
        delivery.ResponseStatus,
        delivery.LastError,
        delivery.CreatedAt,
        delivery.CompletedAt,
        delivery.ReplayOfDeliveryId,
        delivery.Sandbox);
}

public sealed record WebhookTestView(Guid DeliveryId, bool Success, int? ResponseStatus, string? Error);
