using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

public sealed class QualityReferenceReader(
    QualityDbContext database,
    IItemCatalog items,
    IUomConverter uomConverter,
    IHttpContextAccessor httpContextAccessor) : IQualityReferenceReader
{
    public async Task<bool> VerifyDisposition(
        QualityDispositionReference reference,
        CancellationToken cancellationToken)
    {
        var tenantId = InventoryQualityRequest.Tenant(httpContextAccessor);
        var inspectionId = reference.InspectionId is { } requestedInspection && requestedInspection != Guid.Empty
            ? requestedInspection
            : (Guid?)null;
        var nonconformanceId = reference.NonconformanceId is { } requestedNonconformance && requestedNonconformance != Guid.Empty
            ? requestedNonconformance
            : (Guid?)null;

        if ((inspectionId is null && nonconformanceId is null)
            || reference.LegalEntityId == Guid.Empty
            || reference.ItemId == Guid.Empty
            || reference.RequestedQuantity <= 0)
        {
            return false;
        }

        ItemSnapshot item;

        try
        {
            item = await items.Get(tenantId, reference.ItemId, cancellationToken);
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND)
        {
            return false;
        }

        bool LotMatches(Guid? entityLotId) =>
            item.Tracking.LotTracked
                ? reference.LotId is { } lotId && entityLotId == lotId
                : entityLotId is null || entityLotId == reference.LotId;

        var requested = Math.Round(reference.RequestedQuantity, 6, MidpointRounding.AwayFromZero);

        if (inspectionId is { } inspectionKey)
        {
            var inspection = await database.Inspections
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId
                        && x.Id == inspectionKey
                        && x.LegalEntityId == reference.LegalEntityId
                        && x.ItemId == reference.ItemId,
                    cancellationToken);

            if (inspection is null || !LotMatches(inspection.LotId))
            {
                return false;
            }

            if (nonconformanceId is null)
            {
                if (inspection.Status != QualityStatuses.InspectionPassed || inspection.Quantity is not { } inspectedQuantity)
                {
                    return false;
                }

                var inspectedBase = await ConvertOrDefaultAsync(
                    tenantId,
                    inspectedQuantity,
                    inspection.Uom,
                    item,
                    cancellationToken);

                if (inspectedBase is null)
                {
                    return false;
                }

                var reversing = string.Equals(
                    reference.TargetStatus,
                    StockStatuses.QualityHold,
                    StringComparison.Ordinal);

                if (reversing)
                {
                    if (!string.IsNullOrWhiteSpace(reference.CurrentStatus)
                        && !string.Equals(reference.CurrentStatus, StockStatuses.Available, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    if (Math.Round(inspection.ReleasedQuantity, 6, MidpointRounding.AwayFromZero) < requested)
                    {
                        return false;
                    }
                }
                else
                {
                    var releasing = string.IsNullOrWhiteSpace(reference.TargetStatus)
                        || string.Equals(reference.TargetStatus, StockStatuses.Available, StringComparison.Ordinal);
                    var currentAllowed = string.IsNullOrWhiteSpace(reference.CurrentStatus)
                        || string.Equals(reference.CurrentStatus, StockStatuses.QualityHold, StringComparison.Ordinal)
                        || (releasing && string.Equals(reference.CurrentStatus, StockStatuses.Blocked, StringComparison.Ordinal));

                    if (!currentAllowed)
                    {
                        return false;
                    }

                    var unreleased = Math.Round(
                        inspectedBase.Value - inspection.ReleasedQuantity,
                        6,
                        MidpointRounding.AwayFromZero);

                    if (unreleased < requested)
                    {
                        return false;
                    }
                }
            }
        }

        if (nonconformanceId is { } nonconformanceKey)
        {
            var nonconformance = await database.Nonconformances
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId
                        && x.Id == nonconformanceKey
                        && x.LegalEntityId == reference.LegalEntityId
                        && x.ItemId == reference.ItemId,
                    cancellationToken);

            if (nonconformance is null
                || !LotMatches(nonconformance.LotId)
                || nonconformance.Status != QualityStatuses.NonconformanceOpen
                || string.Equals(reference.TargetStatus, StockStatuses.QualityHold, StringComparison.Ordinal)
                || string.Equals(reference.CurrentStatus, StockStatuses.Available, StringComparison.Ordinal))
            {
                return false;
            }

            var remainingBase = await ConvertOrDefaultAsync(
                tenantId,
                nonconformance.RemainingQuantity,
                nonconformance.Uom,
                item,
                cancellationToken);

            if (remainingBase is null
                || Math.Round(remainingBase.Value, 6, MidpointRounding.AwayFromZero) < requested)
            {
                return false;
            }
        }

        return true;
    }

    private async Task<decimal?> ConvertOrDefaultAsync(
        Guid tenantId,
        decimal value,
        string fromUom,
        ItemSnapshot item,
        CancellationToken cancellationToken)
    {
        var sourceUom = string.IsNullOrWhiteSpace(fromUom) ? item.BaseUom : fromUom;

        if (string.Equals(sourceUom, item.BaseUom, StringComparison.OrdinalIgnoreCase))
        {
            return Math.Round(value, 6, MidpointRounding.AwayFromZero);
        }

        try
        {
            return Math.Round(
                await uomConverter.Convert(tenantId, value, sourceUom, item.BaseUom, item.ItemId, cancellationToken),
                6,
                MidpointRounding.AwayFromZero);
        }
        catch (Rejection)
        {
            return null;
        }
    }
}

internal static class InventoryQualityRequest
{
    internal static Guid Tenant(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.User.Session().RequiredTenantId
        ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The quality module requires an active request.");
}
