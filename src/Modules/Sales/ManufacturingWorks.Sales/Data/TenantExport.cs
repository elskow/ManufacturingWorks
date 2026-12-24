using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Sales;

internal sealed class SalesTenantExportContributor(SalesDbContext database) : ITenantExportContributor
{
    public string Module => "sales";

    public Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken) =>
        TenantSnapshotExport.WriteTablesAsync(database, tenantId, Module, sink, null, cancellationToken);
}
