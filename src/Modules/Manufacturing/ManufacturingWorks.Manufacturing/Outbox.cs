using System.Text.Json;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Manufacturing;

internal static class Outbox
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal static OutboxMessage Create(
        Guid tenantId,
        Guid eventId,
        string type,
        object payload,
        DateTimeOffset occurredAt,
        string correlationId) => new()
    {
        Id = eventId,
        TenantId = tenantId,
        Type = type,
        Payload = JsonSerializer.Serialize(payload, Options),
        OccurredAt = occurredAt,
        CorrelationId = correlationId,
    };

    internal static void Add(ManufacturingDbContext database, OutboxMessage message) =>
        database.OutboxMessages.Add(message);
}
