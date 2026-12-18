using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

internal sealed class QualityScopeTransactionReader(QualityDbContext database) : IOpenScopeTransactionReader
{
    public async Task<IReadOnlyList<OpenScopeDocument>> FindOpenAsync(
        Guid tenantId,
        ScopeType scopeType,
        Guid scopeId,
        CancellationToken cancellationToken)
    {
        var documents = new List<OpenScopeDocument>();

        if (scopeType != ScopeType.LegalEntity)
        {
            return documents;
        }

        var inspections = await database.Inspections
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && (x.Status == QualityStatuses.InspectionPending || x.Status == QualityStatuses.InspectionInProgress))
            .Select(x => new { x.Id, x.InspectionNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(inspections.Select(x => Document("inspection", x.Id, x.InspectionNumber, x.Status)));

        var nonconformances = await database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == QualityStatuses.NonconformanceOpen)
            .Select(x => new { x.Id, x.NonconformanceNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(nonconformances.Select(x => Document("nonconformance", x.Id, x.NonconformanceNumber, x.Status)));

        var correctiveActions = await database.CorrectiveActions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == scopeId
                && x.Status == QualityStatuses.CorrectiveActionOpen)
            .Select(x => new { x.Id, x.ActionNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(correctiveActions.Select(x => Document("corrective_action", x.Id, x.ActionNumber, x.Status)));

        return documents;
    }

    private static OpenScopeDocument Document(string documentType, Guid id, string documentNumber, string status) => new(
        "Quality",
        documentType,
        id,
        string.IsNullOrWhiteSpace(documentNumber) ? id.ToString() : documentNumber,
        status);
}
