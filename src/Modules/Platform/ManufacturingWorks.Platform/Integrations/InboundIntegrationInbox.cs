using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

internal sealed class InboundIntegrationInbox(PlatformDbContext database) : IInboundIntegrationInbox
{
    public async Task<InboundIntegrationReceipt> ReceiveAsync(
        InboundIntegrationRequest request,
        CancellationToken cancellationToken)
    {
        var source = IntegrationValidation.InboxSource(request.Source);
        var externalId = IntegrationValidation.InboxKey(request.ExternalId, "externalId");
        var idempotencyKey = IntegrationValidation.InboxKey(request.IdempotencyKey, "idempotencyKey");
        IntegrationValidation.RequireInboxKey(externalId, idempotencyKey);
        var payload = IntegrationValidation.ValidatePayload(request.Payload);
        var payloadHash = IntegrationValidation.HashPayload(payload);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var lockKeys = new List<string>();

        if (idempotencyKey is not null)
        {
            lockKeys.Add($"integration-inbox:{request.TenantId:N}:{source}:idempotency:{idempotencyKey}");
        }

        if (externalId is not null)
        {
            lockKeys.Add($"integration-inbox:{request.TenantId:N}:{source}:external:{externalId}");
        }

        foreach (var lockKey in lockKeys.Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal))
        {
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
                cancellationToken);
        }

        var matches = await database.IntegrationInboxMessages
            .AsNoTracking()
            .Where(x => x.TenantId == request.TenantId
                && x.Source == source
                && ((idempotencyKey != null && x.IdempotencyKey == idempotencyKey)
                    || (externalId != null && x.ExternalId == externalId)))
            .Take(2)
            .ToListAsync(cancellationToken);

        if (matches.Count > 1)
        {
            throw Conflict("The externalId and idempotencyKey identify different inbox messages.");
        }

        if (matches.Count == 1)
        {
            var existing = matches[0];

            if (!string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal))
            {
                throw Conflict("The inbox key was already used with a different payload.");
            }

            if (idempotencyKey is not null
                && existing.IdempotencyKey is not null
                && !string.Equals(existing.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
            {
                throw Conflict("The externalId already maps to a different idempotencyKey.");
            }

            if (externalId is not null
                && existing.ExternalId is not null
                && !string.Equals(existing.ExternalId, externalId, StringComparison.Ordinal))
            {
                throw Conflict("The idempotencyKey already maps to a different externalId.");
            }

            return ToReceipt(existing, duplicate: true);
        }

        var message = new IntegrationInboxMessage
        {
            Id = Guid.NewGuid(),
            TenantId = request.TenantId,
            Source = source,
            ExternalId = externalId,
            IdempotencyKey = idempotencyKey,
            PayloadHash = payloadHash,
            Payload = payload,
            Status = IntegrationInboxStatuses.Received,
            ReceivedAt = DateTimeOffset.UtcNow,
            Version = 1,
        };

        database.IntegrationInboxMessages.Add(message);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ToReceipt(message, duplicate: false);
    }

    public async Task<InboundIntegrationReceipt> MarkProcessedAsync(
        Guid tenantId,
        Guid messageId,
        string? responseJson,
        CancellationToken cancellationToken)
    {
        var response = IntegrationValidation.ResponseJson(responseJson);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var message = await LockAsync(tenantId, messageId, cancellationToken) ?? throw NotFound();

        if (message.Status == IntegrationInboxStatuses.Processed)
        {
            return ToReceipt(message, duplicate: true);
        }

        if (message.Status == IntegrationInboxStatuses.Failed)
        {
            throw Conflict("A failed inbox message cannot be marked processed.");
        }

        var updated = message with
        {
            Status = IntegrationInboxStatuses.Processed,
            ResponseJson = response,
            Error = null,
            ProcessedAt = DateTimeOffset.UtcNow,
            Version = message.Version + 1,
        };

        database.Entry(message).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ToReceipt(updated, duplicate: false);
    }

    public async Task<InboundIntegrationReceipt> MarkFailedAsync(
        Guid tenantId,
        Guid messageId,
        string error,
        CancellationToken cancellationToken)
    {
        var failure = IntegrationValidation.InboxError(error);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var message = await LockAsync(tenantId, messageId, cancellationToken) ?? throw NotFound();

        if (message.Status == IntegrationInboxStatuses.Failed)
        {
            return ToReceipt(message, duplicate: true);
        }

        if (message.Status == IntegrationInboxStatuses.Processed)
        {
            throw Conflict("A processed inbox message cannot be marked failed.");
        }

        var updated = message with
        {
            Status = IntegrationInboxStatuses.Failed,
            Error = failure,
            ProcessedAt = DateTimeOffset.UtcNow,
            Version = message.Version + 1,
        };

        database.Entry(message).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ToReceipt(updated, duplicate: false);
    }

    public async Task<InboundIntegrationReceipt?> FindAsync(
        Guid tenantId,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        var message = await database.IntegrationInboxMessages
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == messageId, cancellationToken);

        return message is null ? null : ToReceipt(message, duplicate: false);
    }

    private async Task<IntegrationInboxMessage?> LockAsync(
        Guid tenantId,
        Guid messageId,
        CancellationToken cancellationToken) =>
        await database.IntegrationInboxMessages
            .FromSqlInterpolated(
                $"""
                SELECT * FROM platform.integration_inbox_messages
                WHERE id = {messageId} AND tenant_id = {tenantId}
                FOR UPDATE
                """)
            .FirstOrDefaultAsync(cancellationToken);

    private static InboundIntegrationReceipt ToReceipt(IntegrationInboxMessage message, bool duplicate) =>
        new(
            message.Id,
            message.TenantId,
            message.Source,
            message.ExternalId,
            message.IdempotencyKey,
            message.Payload,
            message.PayloadHash,
            message.Status,
            message.ResponseJson,
            message.Error,
            message.ReceivedAt,
            message.ProcessedAt,
            message.Version,
            duplicate);

    private static Rejection NotFound() =>
        new(RejectionCodes.PLATFORM_INTEGRATION_INBOX_NOT_FOUND, "The inbox message does not exist.");

    private static Rejection Conflict(string message) =>
        new(RejectionCodes.PLATFORM_INTEGRATION_INBOX_CONFLICT, message);
}
