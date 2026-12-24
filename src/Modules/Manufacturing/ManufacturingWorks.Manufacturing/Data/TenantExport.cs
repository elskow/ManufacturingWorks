using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Manufacturing;

internal sealed class ManufacturingTenantExportContributor(ManufacturingDbContext database) : ITenantExportContributor
{
    public string Module => "manufacturing";

    public Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken) =>
        TenantSnapshotExport.WriteTablesAsync(database, tenantId, Module, sink, null, cancellationToken);
}
