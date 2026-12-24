using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Procurement;

internal sealed class ProcurementTenantExportContributor(ProcurementDbContext database) : ITenantExportContributor
{
    public string Module => "procurement";

    public Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken) =>
        TenantSnapshotExport.WriteTablesAsync(database, tenantId, Module, sink, null, cancellationToken);
}
