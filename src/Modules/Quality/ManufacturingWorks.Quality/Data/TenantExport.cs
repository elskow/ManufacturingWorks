using ManufacturingWorks.Contracts.Platform;

namespace ManufacturingWorks.Quality;

internal sealed class QualityTenantExportContributor(QualityDbContext database) : ITenantExportContributor
{
    public string Module => "quality";

    public Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken) =>
        TenantSnapshotExport.WriteTablesAsync(database, tenantId, Module, sink, null, cancellationToken);
}
