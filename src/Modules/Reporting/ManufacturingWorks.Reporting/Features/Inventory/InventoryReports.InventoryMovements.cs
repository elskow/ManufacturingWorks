using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> InventoryMovements(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        Guid? itemId,
        Guid? warehouseId,
        Guid? lotId,
        Guid? serialId,
        string? stockStatus,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(
                new InventoryMovementReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        entities,
                        "Inventory",
                        toDate,
                        0),
                    fromDate,
                    toDate,
                    []),
                [scope.RequestedEntityId]);
        }

        var entity = scope.Entity;
        (fromDate, toDate) = ReportScope.Period(from, to);
        await ReportScope.ValidateFiltersAsync(
            database,
            session.RequiredTenantId,
            [entity.LegalEntityId],
            warehouseId,
            itemId,
            lotId,
            serialId,
            null,
            null,
            cancellationToken);
        var normalizedStatus = NormalizeStockStatusFilter(stockStatus);
        var normalizedOwnership = ReportScope.Ownership(ownership);
        var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
        var entries = await MovementsAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            fromInstant,
            toInstant,
            itemId,
            warehouseId,
            lotId,
            serialId,
            normalizedStatus,
            normalizedOwnership,
            ownerPartyId,
            cancellationToken);

        var rows = entries
            .Select(entry => new InventoryMovementRow(
                entry.MovementId,
                entry.LegalEntityId,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
                entry.Uom,
                entry.WarehouseId,
                entry.WarehouseCode,
                entry.WarehouseName,
                entry.StorageLocationId,
                entry.StorageLocationCode,
                entry.StorageLocationName,
                entry.LotId,
                entry.LotCode,
                entry.SerialId,
                entry.StockStatus,
                entry.Ownership,
                entry.OwnerPartyId,
                entry.MovementType,
                entry.Quantity >= 0m ? "in" : "out",
                entry.SourceModule,
                entry.SourceType,
                entry.SourceId,
                entry.DocumentNumber,
                new ReportDocumentRef(
                    entry.SourceModule,
                    entry.SourceType,
                    entry.SourceId,
                    entry.DocumentNumber),
                ReportFormat.Quantity(entry.Quantity, entry.Uom),
                ReportFormat.Money(entry.Value, entry.Currency),
                ReportFormat.Quantity(entry.RunningQuantity, entry.Uom),
                entry.PostedAt,
                entry.PostedAt))
            .ToList();

        return Results.Ok(new InventoryMovementReport(
            ReportScope.Envelope(
                session.RequiredTenantId,
                entities,
                "Inventory",
                toDate,
                rows.Count),
            fromDate,
            toDate,
            rows));
    }
}
