using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.SharedKernel;

public sealed class OutboxFeed<TContext, TMessage>(TContext context, string module) : IOutboxFeed
    where TContext : DbContext
    where TMessage : class, IOutboxMessage
{
    public string Module => module;

    public async Task<IReadOnlyList<OutboxEvent>> ReadAfterAsync(DateTimeOffset oc
        urredAfter, Guid idAfter, int limit, CancellationToken cancellationToken)
    {
        var messages = await context.Set<TMessage>()
            .AsNoTracking()
            .Where(x => x.OccurredAt > occurredAfter || (x.OccurredAt == occurredAfter && x.Id > idAfter))
            .OrderBy(x => x.OccurredAt)
            .ThenBy(x => x.Id)
            .Take(limit)
            .Select(x => new { x.Id, x.TenantId, x.Type, x.Payload, x.OccurredAt, x.CorrelationId })
            .ToListAsync(cancellationToken);

        return messages
            .Select(x => new OutboxEvent(module, x.Id, x.TenantId, x.Type, x.Payload, x.OccurredAt, x.CorrelationId))
            .ToArray();
    }

    public async Task<IReadOnlyList<OutboxEvent>> ReadPendingAsync(int limit, CancellationToken cancellationToken)
    {
        var messages = await context.Set<TMessage>()
            .AsNoTracking()
            .Where(x => x.DispatchedAt == null)
            .OrderBy(x => x.OccurredAt)
            .Take(limit)
            .Select(x => new { x.Id, x.TenantId, x.Type, x.Payload, x.OccurredAt, x.CorrelationId })
            .ToListAsync(cancellationToken);

        return messages
            .Select(x => new OutboxEvent(module, x.Id, x.TenantId, x.Type, x.Payload, x.OccurredAt, x.CorrelationId))
            .ToArray();
    }

    public async Task MarkDispatchedAsync(
        IReadOnlyCollection<OutboxEvent> events,
        DateTimeOffset dispatchedAt,
        CancellationToken cancellationToken)
    {
        var ids = events.Select(x => x.Id).ToArray();

        if (ids.Length == 0)
        {
            return;
        }

        await context.Set<TMessage>()
            .Where(x => ids.Contains(x.Id) && x.DispatchedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.DispatchedAt, dispatchedAt),
    
 

        cancellationToken);
    }
}

publi
 static class OutboxFeedRegistration
{
    public static IServiceCollection AddOutboxFeed<TContext, TMessage>(this IServiceCollection services, string module)
        where TContext : DbContext
        where TMessage
    :
    class
    ,
    IOutboxMessage
    {
    services
    .
    AddScoped
    <
    IOutboxFeed
    >
    (
    provider
    =>
    new
    OutboxFeed
    <
    TContext
    ,
    TMessage
    >
    (
    provider
    .
    GetRequiredService
    <
    TContext
    >
    (
    )
    ,
    modu
e);

        return services;
    }
}
