using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;

namespace ManufacturingWorks.Platform.Integrations;

public sealed record IntegrationExternalReferenceUpsertRequest(
    string? Module,
    string? EntityType,
    Guid? EntityId,
    string? ExternalSystem,
    string? ExternalId);

public sealed record IntegrationExternalReferenceView(
    Guid Id,
    string Module,
    string EntityType,
    Guid EntityId,
    string ExternalSystem,
    string ExternalId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version)
{
    internal static IntegrationExternalReferenceView From(IntegrationExternalReference reference) => new(
        reference.Id,
        reference.Module,
        reference.EntityType,
        reference.EntityId,
        reference.ExternalSystem,
        reference.ExternalId,
        reference.CreatedAt,
        reference.UpdatedAt,
        reference.Version);

    internal static IntegrationExternalReferenceView From(ExternalReferenceSnapshot reference) => new(
        reference.Id,
        reference.Module,
        reference.EntityType,
        reference.EntityId,
        reference.ExternalSystem,
        reference.ExternalId,
        reference.CreatedAt,
        reference.UpdatedAt,
        reference.Version);
}

public sealed record IntegrationInboxRequest(
    string? Source,
    string? ExternalId,
    string? IdempotencyKey,
    JsonElement Payload);

public sealed record IntegrationInboxMessageView(
    Guid Id,
    string Source,
    string? ExternalId,
    string? IdempotencyKey,
    string PayloadHash,
    JsonElement Payload,
    string Status,
    JsonElement? ResponseJson,
    string? Error,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? ProcessedAt,
    int Version)
{
    internal static IntegrationInboxMessageView From(IntegrationInboxMessage message) => new(
        message.Id,
        message.Source,
        message.ExternalId,
        message.IdempotencyKey,
        message.PayloadHash,
        Parse(message.Payload),
        message.Status,
        ParseOrNull(message.ResponseJson),
        message.Error,
        message.ReceivedAt,
        message.ProcessedAt,
        message.Version);

    internal static IntegrationInboxMessageView From(InboundIntegrationReceipt receipt) => new(
        receipt.Id,
        receipt.Source,
        receipt.ExternalId,
        receipt.IdempotencyKey,
        receipt.PayloadHash,
        Parse(receipt.Payload),
        receipt.Status,
        ParseOrNull(receipt.ResponseJson),
        receipt.Error,
        receipt.ReceivedAt,
        receipt.ProcessedAt,
        receipt.Version);

    private static JsonElement Parse(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static JsonElement? ParseOrNull(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
}

public sealed record IntegrationInboxReceiptView(
    Guid Id,
    string Source,
    string? ExternalId,
    string? IdempotencyKey,
    string PayloadHash,
    JsonElement Payload,
    string Status,
    JsonElement? ResponseJson,
    string? Error,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? ProcessedAt,
    int Version,
    bool Duplicate,
    string Outcome)
{
    internal static IntegrationInboxReceiptView From(InboundIntegrationReceipt receipt) => new(
        receipt.Id,
        receipt.Source,
        receipt.ExternalId,
        receipt.IdempotencyKey,
        receipt.PayloadHash,
        JsonSerializer.Deserialize<JsonElement>(receipt.Payload),
        receipt.Status,
        receipt.ResponseJson is null ? null : JsonSerializer.Deserialize<JsonElement>(receipt.ResponseJson),
        receipt.Error,
        receipt.ReceivedAt,
        receipt.ProcessedAt,
        receipt.Version,
        receipt.Duplicate,
        receipt.Duplicate ? "duplicate" : "created");
}

public sealed record IntegrationLogEntry(
    string Type,
    string Source,
    string Status,
    string? Method,
    string? Endpoint,
    int? StatusCode,
    string? ExternalId,
    DateTimeOffset OccurredAt,
    string? Detail);
