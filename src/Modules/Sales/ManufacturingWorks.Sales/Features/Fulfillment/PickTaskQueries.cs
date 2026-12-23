using ManufacturingWorks.Contracts;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static class PickTaskQueries
{
    internal static Task<PickTask?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid pickTaskId,
        CancellationToken cancellationToken) =>
        database.PickTasks
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == pickTaskId,
                cancellationToken);

    internal static async Task<PickTask> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid pickTaskId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.pick_tasks
            WHERE tenant_id = {tenantId} AND id = {pickTaskId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.PickTasks
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == pickTaskId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No pick task matches the identifier.");
    }

    internal static Task<List<PickTaskLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid pickTaskId,
        CancellationToken cancellationToken) =>
        database.PickTaskLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PickTaskId == pickTaskId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static Task<List<PickTaskLine>> LockLinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid pickTaskId,
        CancellationToken cancellationToken) =>
        database.PickTaskLines
            .Where(x => x.TenantId == tenantId && x.PickTaskId == pickTaskId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<PickTaskView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        PickTask task,
        CancellationToken cancellationToken)
    {
        var delivery = await database.DeliveryRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == task.DeliveryRequestId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No delivery request matches the identifier.");

        var lines = await LinesAsync(database, tenantId, task.Id, cancellationToken);
        return View(task, delivery, lines);
    }

    internal static PickTaskView View(
        PickTask task,
        DeliveryRequest delivery,
        IEnumerable<PickTaskLine> lines) => new(
        task.Id,
        task.Number,
        task.DeliveryRequestId,
        delivery.DocumentNumber,
        delivery.SalesOrderId,
        task.LegalEntityId,
        task.WarehouseId,
        task.StorageLocationId,
        task.Status,
        task.CreatedBy,
        task.CreatedAt,
        task.CompletedAt,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new PickTaskLineView(
                line.Id,
                line.LineNumber,
                line.DeliveryRequestLineId,
                line.ItemId,
                line.LotId,
                line.SerialId,
                Format.Quantity(line.Quantity, line.Uom),
                Format.Quantity(line.PickedQuantity, line.Uom),
                line.StorageLocationId,
                line.Status))
            .ToList(),
        task.Version);
}
