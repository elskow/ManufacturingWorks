using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Platform.Control;

public sealed class PlatformAttachmentDirectory(PlatformDbContext database) : IAttachmentDirectory
{
    public async Task<AttachmentSnapshot?> Get(
        Guid tenantId,
        Guid attachmentId,
        CancellationToken cancellationToken)
    {
        var attachment = await database.Attachments
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == attachmentId, cancellationToken);

        return attachment is null
            ? null
            : new AttachmentSnapshot(attachment.Id, attachment.TenantId, attachment.EntityType, attachment.EntityId);
    }
}

public sealed class PlatformAttachmentEntityValidator(PlatformDbContext database) : IAttachmentEntityValidator
{
    public bool Supports(string entityType) => entityType switch
    {
        "tenant" or "organization" or "legal_entity" or "facility" or "warehouse" or "storage_location" => true,
        _ => false,
    };

    public async Task<AttachmentEntityScope?> ResolveAsync(
        Guid tenantId,
        string entityType,
        Guid entityId,
        CancellationToken cancellationToken)
    {
        return entityType switch
        {
            "tenant" => await ExistsAsync(database.Tenants, tenantId, entityId, cancellationToken)
                ? new AttachmentEntityScope("tenant", entityId)
                : null,
            "organization" => await database.Organizations.AsNoTracking()
                .AnyAsync(x => x.Id == entityId && x.TenantId == tenantId, cancellationToken)
                ? new AttachmentEntityScope("organization", entityId)
                : null,
            "legal_entity" => await database.LegalEntities.AsNoTracking()
                .AnyAsync(x => x.Id == entityId && x.TenantId == tenantId, cancellationToken)
                ? new AttachmentEntityScope("legal_entity", entityId)
                : null,
            "facility" => await database.Facilities.AsNoTracking()
                .AnyAsync(x => x.Id == entityId && x.TenantId == tenantId, cancellationToken)
                ? new AttachmentEntityScope("facility", entityId)
                : null,
            "warehouse" => await database.Warehouses.AsNoTracking()
                .AnyAsync(x => x.Id == entityId && x.TenantId == tenantId, cancellationToken)
                ? new AttachmentEntityScope("warehouse", entityId)
                : null,
            "storage_location" => await database.StorageLocations.AsNoTracking()
                .AnyAsync(x => x.Id == entityId && x.TenantId == tenantId, cancellationToken)
                ? new AttachmentEntityScope("storage_location", entityId)
                : null,
            _ => null,
        };
    }

    private static async Task<bool> ExistsAsync(
        DbSet<Tenant> tenants,
        Guid tenantId,
        Guid entityId,
        CancellationToken cancellationToken) =>
        entityId == tenantId
        && await tenants.AsNoTracking().AnyAsync(x => x.Id == entityId, cancellationToken);
}

public sealed class AttachmentStorageValidator(
    IConfiguration configuration,
    IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment()
            && string.IsNullOrWhiteSpace(configuration["Storage:AttachmentRoot"]))
        {
            throw new InvalidOperationException(
                "Storage:AttachmentRoot must be configured outside Development; attachments have no temporary fallback.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
