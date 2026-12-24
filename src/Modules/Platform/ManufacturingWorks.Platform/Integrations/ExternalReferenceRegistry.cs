using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Control;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

internal sealed class ExternalReferenceRegistry(
    PlatformDbContext database,
    IHttpContextAccessor httpContextAccessor) : IExternalReferenceRegistry
{
    public async Task<ExternalReferenceSnapshot> UpsertAsync(
        Guid tenantId,
        string module,
        string entityType,
        Guid entityId,
        string externalSystem,
        string externalId,
        CancellationToken cancellationToken)
    {
        var normalizedModule = IntegrationValidation.Required(
            module,
            "module",
            IntegrationValidation.MaxModuleLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);
        var normalizedEntityType = IntegrationValidation.Required(
            entityType,
            "entityType",
            IntegrationValidation.MaxEntityTypeLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);
        var normalizedEntityId = IntegrationValidation.RequiredEntityId(entityId);
        var normalizedExternalSystem = IntegrationValidation.Required(
            externalSystem,
            "externalSystem",
            IntegrationValidation.MaxExternalSystemLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);
        var normalizedExternalId = IntegrationValidation.Required(
            externalId,
            "externalId",
            IntegrationValidation.MaxExternalIdLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"integration-external-reference:{tenantId:N}:{normalizedModule}:{normalizedEntityType}:{normalizedExternalSystem}:{normalizedExternalId}";
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);

        var existing = await database.IntegrationExternalReferences
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.Module == normalizedModule
                    && x.EntityType == normalizedEntityType
                    && x.ExternalSystem == normalizedExternalSystem
                    && x.ExternalId == normalizedExternalId,
                cancellationToken);

        if (existing is null)
        {
            var now = DateTimeOffset.UtcNow;
            var reference = new IntegrationExternalReference
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Module = normalizedModule,
                EntityType = normalizedEntityType,
                EntityId = normalizedEntityId,
                ExternalSystem = normalizedExternalSystem,
                ExternalId = normalizedExternalId,
                CreatedAt = now,
                UpdatedAt = now,
                Version = 1,
            };

            database.IntegrationExternalReferences.Add(reference);
            await AuditMutationAsync(
                tenantId,
                "integration.external-reference.created",
                null,
                reference,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return ToSnapshot(reference);
        }

        if (existing.EntityId == normalizedEntityId)
        {
            await transaction.CommitAsync(cancellationToken);
            return ToSnapshot(existing);
        }

        var updated = existing with
        {
            EntityId = normalizedEntityId,
            UpdatedAt = DateTimeOffset.UtcNow,
            Version = existing.Version + 1,
        };

        database.Entry(existing).CurrentValues.SetValues(updated);
        await AuditMutationAsync(
            tenantId,
            "integration.external-reference.updated",
            existing,
            updated,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ToSnapshot(updated);
    }

    public async Task<ExternalReferenceSnapshot?> FindAsync(
        Guid tenantId,
        string module,
        string entityType,
        string externalSystem,
        string externalId,
        CancellationToken cancellationToken)
    {
        var normalizedModule = IntegrationValidation.Required(
            module,
            "module",
            IntegrationValidation.MaxModuleLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);
        var normalizedEntityType = IntegrationValidation.Required(
            entityType,
            "entityType",
            IntegrationValidation.MaxEntityTypeLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);
        var normalizedExternalSystem = IntegrationValidation.Required(
            externalSystem,
            "externalSystem",
            IntegrationValidation.MaxExternalSystemLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);
        var normalizedExternalId = IntegrationValidation.Required(
            externalId,
            "externalId",
            IntegrationValidation.MaxExternalIdLength,
            RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID);

        var reference = await database.IntegrationExternalReferences
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.Module == normalizedModule
                    && x.EntityType == normalizedEntityType
                    && x.ExternalSystem == normalizedExternalSystem
                    && x.ExternalId == normalizedExternalId,
                cancellationToken);

        return reference is null ? null : ToSnapshot(reference);
    }

    private async Task AuditMutationAsync(
        Guid tenantId,
        string action,
        IntegrationExternalReference? before,
        IntegrationExternalReference after,
        CancellationToken cancellationToken)
    {
        var http = httpContextAccessor.HttpContext;

        if (http is not null)
        {
            Guid? actorUserId = Guid.TryParse(
                http.User.FindFirst(SessionClaims.UserId)?.Value,
                out var parsed)
                ? parsed
                : null;

            await TenancySupport.AuditAsync(
                database,
                http,
                tenantId,
                null,
                actorUserId,
                "tenant",
                tenantId,
                action,
                nameof(IntegrationExternalReference),
                after.Id,
                before,
                after,
                cancellationToken);
            return;
        }

        database.AuditRecords.Add(new AuditRecord
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Actor = "integration",
            ScopeType = "tenant",
            ScopeId = tenantId,
            Action = action,
            EntityType = nameof(IntegrationExternalReference),
            EntityId = after.Id,
            BeforeJson = before is null ? null : AuditJson.Serialize(before),
            AfterJson = AuditJson.Serialize(after),
            CorrelationId = "",
            OccurredAt = DateTimeOffset.UtcNow,
        });

        await database.SaveChangesAsync(cancellationToken);
    }

    private static ExternalReferenceSnapshot ToSnapshot(IntegrationExternalReference reference) => new(
        reference.Id,
        reference.TenantId,
        reference.Module,
        reference.EntityType,
        reference.EntityId,
        reference.ExternalSystem,
        reference.ExternalId,
        reference.Version,
        reference.CreatedAt,
        reference.UpdatedAt);
}
