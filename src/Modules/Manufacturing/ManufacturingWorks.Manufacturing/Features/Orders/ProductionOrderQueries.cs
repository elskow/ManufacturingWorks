using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static class ProductionOrderQueries
{
    internal static Task<ProductionOrder?> FindAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        CancellationToken cancellationToken) =>
        database.ProductionOrders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == productionOrderId,
                cancellationToken);

    internal static async Task<ProductionOrder?> LockAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.production_orders
            WHERE tenant_id = {tenantId} AND id = {productionOrderId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.ProductionOrders
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == productionOrderId,
                cancellationToken);
    }

    internal static Task<List<ProductionOrderMaterial>> MaterialsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        CancellationToken cancellationToken) =>
        database.ProductionOrderMaterials
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<List<ProductionOrderMaterial>> LockMaterialsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.production_order_materials
            WHERE tenant_id = {tenantId} AND production_order_id = {productionOrderId}
            ORDER BY line_number
            FOR UPDATE
            """,
            cancellationToken);

        return await database.ProductionOrderMaterials
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
    }

    internal static Task<List<ProductionOrderOperation>> OperationsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        CancellationToken cancellationToken) =>
        database.ProductionOrderOperations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId)
            .OrderBy(x => x.Sequence)
            .ToListAsync(cancellationToken);

    internal static async Task<List<ProductionOrderOperation>> LockOperationsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM manufacturing.production_order_operations
            WHERE tenant_id = {tenantId} AND production_order_id = {productionOrderId}
            ORDER BY sequence
            FOR UPDATE
            """,
            cancellationToken);

        return await database.ProductionOrderOperations
            .Where(x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId)
            .OrderBy(x => x.Sequence)
            .ToListAsync(cancellationToken);
    }

    internal static ProductionOrderView View(
        ProductionOrder order,
        IEnumerable<ProductionOrderMaterial> materials,
        IEnumerable<ProductionOrderOperation> operations,
        IReadOnlyList<BomLine>? outputLines = null)
    {
        var resolvedOutputLines = outputLines ?? OutputLinesFromSnapshot(order);
        var closed = string.Equals(order.Status, ProductionOrderStatuses.Closed, StringComparison.Ordinal);

        return new ProductionOrderView(
            order.Id,
            order.Version,
            order.OrderNumber,
            order.LegalEntityId,
            order.FacilityId,
            order.OutputItemId,
            Format.Quantity(order.PlannedQuantity, order.Uom),
            order.ProductionModel,
            PlannedOrderQueries.ProductionOrderDefinitionRevisionIds(order),
            order.DefinitionId,
            order.DefinitionRevisionId,
            order.RevisionCode,
            order.Status,
            order.PlannedStart,
            order.PlannedFinish,
            Format.Quantity(order.OutputQuantity, order.Uom),
            Format.Quantity(order.ScrapQuantity, order.Uom),
            Format.Quantity(order.LossQuantity, order.Uom),
            order.Yield?.ToString("0.0000", CultureInfo.InvariantCulture),
            order.ParentProductionOrderId,
            order.ParentLotId,
            order.OutputLotId,
            order.MaterialPlanId,
            order.CancellationReason,
            order.HoldReason,
            closed
                ? new ProductionCostFactsView(
                    Format.Money(order.MaterialValue, order.Currency),
                    Format.Money(order.LaborValue, order.Currency),
                    Format.Money(order.MachineValue, order.Currency),
                    Format.Money(order.OverheadValue, order.Currency),
                    Format.Money(order.WipValue, order.Currency))
                : null,
            order.VarianceValue is { } variance
                ? Format.Money(variance, order.Currency)
                : null,
            order.PostingReference,
            order.ReleasedAt,
            order.CompletedAt,
            order.ClosedAt,
            order.CreatedAt,
            order.UpdatedAt,
            materials
                .OrderBy(x => x.LineNumber)
                .Select(line => new ProductionOrderMaterialView(
                    line.Id,
                    line.LineNumber,
                    line.ItemId,
                    Format.Quantity(line.RequiredQuantity, line.Uom),
                    Format.Quantity(line.IssuedQuantity, line.Uom),
                    Format.Quantity(line.ConsumedQuantity, line.Uom),
                    Format.Quantity(line.OverConsumedQuantity, line.Uom),
                    line.ScrapFactor.ToString("0.0000", CultureInfo.InvariantCulture),
                    line.IssuePolicy,
                    line.ReservationId,
                    line.RequiredDate))
                .ToList(),
            operations
                .OrderBy(x => x.Sequence)
                .Select(operation => new ProductionOrderOperationView(
                    operation.Id,
                    operation.Sequence,
                    operation.WorkCenterId,
                    operation.SetupMinutes,
                    operation.RunTimeMinutesPerUnit.ToString("0.0000", CultureInfo.InvariantCulture),
                    Format.Quantity(operation.PlannedQuantity, order.Uom),
                    Format.Quantity(operation.StartedQuantity, order.Uom),
                    Format.Quantity(operation.CompletedQuantity, order.Uom),
                    Format.Quantity(operation.RejectedQuantity, order.Uom),
                    operation.Status,
                    operation.StartedAt,
                    operation.CompletedAt,
                    operation.OperatorUserId))
                .ToList(),
            resolvedOutputLines
                .Select(line => new ProductionOrderOutputLineView(
                    line.ItemId,
                    line.Uom,
                    line.PlannedYieldPercentage?.ToString("0.0000", CultureInfo.InvariantCulture),
                    line.OutputType))
                .ToList(),
            order.DepartmentId);
    }

    internal static IReadOnlyList<BomLine> OutputLinesFromSnapshot(ProductionOrder order)
    {
        if (string.IsNullOrWhiteSpace(order.DefinitionSnapshot))
        {
            return [];
        }

        var snapshot = ProductionDefinitionSnapshots.Parse(order.DefinitionSnapshot);
        return snapshot.Lines
            .Where(line => string.Equals(line.LineType, DefinitionLineTypes.Output, StringComparison.Ordinal))
            .Select(line => new BomLine
            {
                Id = Guid.Empty,
                TenantId = order.TenantId,
                RevisionId = order.DefinitionRevisionId,
                LineNumber = 0,
                LineType = line.LineType,
                ItemId = line.ItemId,
                QuantityPerParent = line.QuantityPerParent,
                Uom = line.Uom,
                ScrapFactor = line.ScrapFactor,
                IssuePolicy = line.IssuePolicy,
                PlannedYieldPercentage = line.PlannedYieldPercentage,
                OutputType = line.OutputType,
            })
            .ToList();
    }

    internal static Task<List<BomLine>> OutputLinesAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid revisionId,
        CancellationToken cancellationToken) =>
        database.BomLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.RevisionId == revisionId
                && x.LineType == DefinitionLineTypes.Output)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<ProductionOrderView> ViewAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        CancellationToken cancellationToken)
    {
        var order = await FindAsync(database, tenantId, productionOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production order matches the identifier.");

        var materials = await MaterialsAsync(database, tenantId, productionOrderId, cancellationToken);
        var operations = await OperationsAsync(database, tenantId, productionOrderId, cancellationToken);
        var outputLines = order.DefinitionSnapshot is null
            ? await OutputLinesAsync(database, tenantId, order.DefinitionRevisionId, cancellationToken)
            : null;

        return View(order, materials, operations, outputLines);

    }

    internal static async Task<bool> HasExecutedFactsAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        Guid productionOrderId,
        CancellationToken cancellationToken) =>
        await database.ProductionReportConsumptions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId,
                cancellationToken)
        || await database.ProductionReportOutputs
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId,
                cancellationToken)
        || await database.ProductionReports
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.ProductionOrderId == productionOrderId,
                cancellationToken);
}
