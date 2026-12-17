using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Accounting;

internal static class Outbox
{
    internal static OutboxMessage Create(
        Guid tenantId,
        Guid eventId,
        string type,
        object payload,
        DateTimeOffset occurredAt,
        string correlationId) =>
        OutboxWriter<OutboxMessage>.Create(tenantId, eventId, type, payload, occurredAt, correlationId);

    internal static void Add(AccountingDbContext database, OutboxMessage message) =>
        OutboxWriter<OutboxMessage>.Add(database, message);
}
