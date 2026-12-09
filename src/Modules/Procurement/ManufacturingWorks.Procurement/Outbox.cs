using System.Text.Json;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Procurement;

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

    internal static void Add(ProcurementDbContext database, OutboxMessage message) =>
        database.OutboxMessages.Add(message);
}
