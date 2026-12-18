using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Reporting;

internal static class KpiCatalog
{
    internal static async Task<KpiDefinition> ResolveAsync(
        ReportingDbContext database,
        string? requestedCode,
        string defaultCode,
        CancellationToken cancellationToken)
    {
        var code = string.IsNullOrWhiteSpace(requestedCode)
            ? defaultCode
            : requestedCode.Trim();
        var definition = await database.KpiDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Code == code, cancellationToken);

        if (definition is null)
        {
            throw new Rejection(
                RejectionCodes.REPORTING_KPI_UNDEFINED,
                $"The KPI definition '{code}' is not registered.",
                new Dictionary<string, string> { ["kpi"] = code });
        }

        return definition;
    }
}
