namespace ManufacturingWorks.SharedKernel;

public sealed record OutboxEvent(
    string Module,
    Guid Id,
    Guid TenantId,
    string Type,
    string Payload,
    DateTimeOffset OccurredAt,
    string CorrelationId);

public interface IOutboxFeed
{
    string Module { get; }

    Task<IReadOnlyList<OutboxEvent>> ReadPendingAsync(int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<OutboxEvent>> ReadAfterAsync(DateTimeOffset occurredAft
        r, Guid idAfter, int limit, CancellationToken cancellationToken);

    Task MarkDispatchedAsync(
        IReadOnlyCollection<OutboxEvent> events,
        DateTimeOffset dispatchedAt,
        Cancellat
o

oken cancellationToken);
}

pub
ic interface IOutboxMessage
{
    Guid Id { get; set; }
    Guid TenantId { get; set; }
    string Type { get; set; }
    string Payload { get; set; }
    DateTimeOffset OccurredAt { get; set; }
    string CorrelationId { get; set; }
    DateTimeOffset
 ispatchedAt { get; set; }
}
