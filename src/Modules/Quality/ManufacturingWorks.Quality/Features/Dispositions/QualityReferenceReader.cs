using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

public sealed class QualityReferenceReader(
    QualityDbContext database,
    IHttpContextAccessor httpContextAccessor) : IQualityReferenceReader
{
    public async Task<bool> VerifyDisposition(
        QualityDispositionReference reference,
        CancellationToken cancellationToken)
    {
        var session = InventoryQualityRequest.Tenant(httpContextAccessor);
        var inspectionId = reference.InspectionId is { } requestedInspection && requestedInspection != Guid.Empty
            ? requestedInspection
            : (Guid?)null;
        var nonconformanceId = reference.NonconformanceId is { } requestedNonconformance && requestedNonconformance != Guid.Empty
            ? requestedNonconformance
            : (Guid?)null;

        if (inspectionId is null && nonconformanceId is null)
        {
            return false;
        }

        if (inspectionId is { } inspection)
        {
            var inspectionExists = await database.Inspections
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == session
                        && x.Id == inspection
                        && x.LegalEntityId == reference.LegalEntityId
                        && x.ItemId == reference.ItemId
                        && (x.LotId == null || x.LotId == reference.LotId),
                    cancellationToken);

            if (!inspectionExists)
            {
                return false;
            }
        }

        if (nonconformanceId is { } nonconformance)
        {
            var nonconformanceExists = await database.Nonconformances
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == session
                        && x.Id == nonconformance
                        && x.LegalEntityId == reference.LegalEntityId
                        && x.ItemId == reference.ItemId
                        && (x.LotId == null || x.LotId == reference.LotId),
                    cancellationToken);

            if (!nonconformanceExists)
            {
                return false;
            }
        }

        return true;
    }
}

internal static class InventoryQualityRequest
{
    internal static Guid Tenant(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.User.Session().RequiredTenantId
        ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The quality module requires an active request.");
}
