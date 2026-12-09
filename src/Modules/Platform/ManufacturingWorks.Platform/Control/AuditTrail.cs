using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Control;

public sealed class AuditTrail(PlatformDbContext database, IHttpContextAccessor httpContextAccessor) : IAuditTrail
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task Append(AuditEntry entry, CancellationToken cancellationToken)
    {
        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The audit trail requires an active request.");

        var session = context.User.Session();

        var record = new AuditRecord
        {
            Id = Guid.NewGuid(),
            TenantId = session.TenantId,
            LegalEntityId = entry.LegalEntityId == Guid.Empty ? null : entry.LegalEntityId,
            ActorUserId = session.UserId,
            ScopeType = session.IsPlatformOperator ? "platform" : "tenant",
            ScopeId = session.IsPlatformOperator ? null : session.TenantId,
            Action = entry.Action,
            EntityType = entry.EntityType,
            EntityId = entry.EntityId,
            BeforeJson = Serialize(entry.Before),
            AfterJson = Serialize(entry.After),
            CorrelationId = context.TraceIdentifier,
            OccurredAt = DateTimeOffset.UtcNow,
        };

        database.AuditRecords.Add(record);
        await database.SaveChangesAsync(cancellationToken);
    }

    private static string? Serialize(object? value) =>
        value is null ? null : JsonSerializer.Serialize(value, SerializerOptions);
}
