using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Reporting;

internal sealed class ReportingTenantExportContributor(ReportingDbContext database) : ITenantExportContributor
{
    public string Module => "reporting";

    public Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken) =>
        TenantSnapshotExport.WriteQueryAsync(
            database,
            tenantId,
            "reporting/kpi_definitions.ndjson",
            "SELECT to_jsonb(k)::text FROM reporting.kpi_definitions k ORDER BY k.code",
            sink,
            cancellationToken);
}
