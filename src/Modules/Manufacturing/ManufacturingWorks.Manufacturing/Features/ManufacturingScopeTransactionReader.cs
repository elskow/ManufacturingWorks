using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal sealed class ManufacturingScopeTransactionReader(ManufacturingDbContext database) : IOpenScopeTransactionReader
{
    public async Task<IReadOnlyList<OpenScopeDocument>> FindOpenAsync(
        Guid tenantId,
        ScopeType scopeType,
        Guid scopeId,
        CancellationToken cancellationToken)
    {
        var documents = new List<OpenScopeDocument>();

        if (scopeType == ScopeType.LegalEntity)
        {
            await AddLegalEntityDocumentsAsync(tenantId, scopeId, documents, cancellationToken);
            return documents;
        }

        if (scopeType == ScopeType.Facility)
        {
            await AddFacilityDocumentsAsync(tenantId, scopeId, documents, cancellationToken);
        }

        return documents;
    }

    private async Task AddLegalEntityDocumentsAsync(
        Guid tenantId,
        Guid legalEntityId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var orders = await database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status != ProductionOrderStatuses.Completed
                && x.Status != ProductionOrderStatuses.Closed
                && x.Status != ProductionOrderStatuses.Cancelled)
            .Select(x => new { x.Id, x.OrderNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(orders.Select(x => Document("production_order", x.Id, x.OrderNumber, x.Status)));

        var plans = await database.MaterialPlans
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status != "completed")
            .Select(x => new { x.Id, x.RunKey, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(plans.Select(x => Document("material_plan", x.Id, x.RunKey, x.Status)));
    }

    private async Task AddFacilityDocumentsAsync(
        Guid tenantId,
        Guid facilityId,
        List<OpenScopeDocument> documents,
        CancellationToken cancellationToken)
    {
        var orders = await database.ProductionOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.FacilityId == facilityId
                && x.Status != ProductionOrderStatuses.Completed
                && x.Status != ProductionOrderStatuses.Closed
                && x.Status != ProductionOrderStatuses.Cancelled)
            .Select(x => new { x.Id, x.OrderNumber, x.Status })
            .ToListAsync(cancellationToken);
        documents.AddRange(orders.Select(x => Document("production_order", x.Id, x.OrderNumber, x.Status)));
    }

    private static OpenScopeDocument Document(string documentType, Guid id, string documentNumber, string status) => new(
        "Manufacturing",
        documentType,
        id,
        string.IsNullOrWhiteSpace(documentNumber) ? id.ToString() : documentNumber,
        status);
}
