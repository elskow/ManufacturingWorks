using ManufacturingWorks.Contracts.Platform;

namespace ManufacturingWorks.Accounting;

internal sealed class AccountingTenantExportContributor(AccountingDbContext database) : ITenantExportContributor
{
    public string Module => "accounting";

    public Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken) =>
        TenantSnapshotExport.WriteTablesAsync(database, tenantId, Module, sink, null, cancellationToken);
}
