using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.MasterData;

internal sealed class MasterDataTenantExportContributor(MasterDataDbContext database) : ITenantExportContributor
{
    public string Module => "masterdata";

    public Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken) =>
        TenantSnapshotExport.WriteTablesAsync(database, tenantId, Module, sink, null, cancellationToken);
}
