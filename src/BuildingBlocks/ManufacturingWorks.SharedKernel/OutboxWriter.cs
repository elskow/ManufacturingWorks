using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.SharedKernel;

public static class OutboxWriter<TMessage>
    where TMessage : class, IOutboxMessage, new()
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static TMessage Create(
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

    public static void Add<TContext>(TContext database, TMessage message)
        where TContext : DbContext =>
        database.Set<TMessage>().Add(message);
}
