using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class DeliveryRequestQueries
{
    internal static Task<DeliveryRequest?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken) =>
        database.DeliveryRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == deliveryRequestId,
                cancellationToken);

    internal static async Task<DeliveryRequest> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.delivery_requests
            WHERE tenant_id = {tenantId} AND id = {deliveryRequestId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.DeliveryRequests
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == deliveryRequestId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No delivery request matches the identifier.");
    }

    internal static Task<List<DeliveryRequestLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken) =>
        database.DeliveryRequestLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<List<DeliveryRequestLine>> LockLinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.delivery_request_lines
            WHERE tenant_id = {tenantId} AND delivery_request_id = {deliveryRequestId}
            ORDER BY line_number
            FOR UPDATE
            """,
            cancellationToken);

        return await database.DeliveryRequestLines
            .Where(x => x.TenantId == tenantId && x.DeliveryRequestId == deliveryRequestId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
    }

    internal static DeliveryRequestView View(
        DeliveryRequest delivery,
        IEnumerable<DeliveryRequestLine> lines,
        DeliveryFulfillmentProgress? progress = null) => new(
        delivery.Id,
        delivery.DocumentNumber,
        delivery.SalesOrderId,
        delivery.LegalEntityId,
        delivery.WarehouseId,
        delivery.Status,
        delivery.ShipDate,
        delivery.ConfirmedAt,
        delivery.CancelledAt,
        delivery.CancellationReason,
        delivery.StockPostingId,
        delivery.StockPostingNumber,
        delivery.InvoiceId,
        delivery.InvoiceNumber,
        delivery.InvoiceDate,
        delivery.GoodsIssueAt,
        delivery.GoodsIssueDate,
        SalesShipTo.View(
            delivery.ShipToName,
            delivery.ShipToLine1,
            delivery.ShipToLine2,
            delivery.ShipToCity,
            delivery.ShipToPostalCode,
            delivery.ShipToCountryCode,
            delivery.ShipToContactName,
            delivery.ShipToContactEmail,
            delivery.ShipToContactPhone),
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new DeliveryRequestLineView(
                line.Id,
                line.LineNumber,
                line.SalesOrderLineId,
                line.ItemId,
                line.LotId,
                line.SerialId,
                line.StorageLocationId,
                Format.Quantity(line.RequestedQuantity, line.Uom),
                Format.Quantity(line.DeliveredQuantity, line.Uom),
                Format.Money(line.UnitPrice, line.Currency),
                Format.Money(line.LineAmount, line.Currency),
                Format.Quantity(progress?.PickedQuantities.GetValueOrDefault(line.Id) ?? 0m, line.Uom),
                Format.Quantity(progress?.PackedQuantities.GetValueOrDefault(line.Id) ?? 0m, line.Uom)))
            .ToList(),
        delivery.Version,
        delivery.ShippingInstructions,
        delivery.Carrier,
        delivery.TrackingNumber,
        delivery.SpecialHandling,
        progress?.PickTask?.Id,
        progress?.PickTask?.Number,
        progress?.PickTask?.Status,
        progress?.PackingComplete ?? false,
        progress?.Shipment is { } shipment
            ? ShipmentQueries.Summary(shipment, progress.ShipmentProof)
            : null);

    internal static async Task<DeliveryRequestView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid deliveryRequestId,
        CancellationToken cancellationToken)
    {
        var delivery = await FindAsync(database, tenantId, deliveryRequestId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No delivery request matches the identifier.");

        var lines = await LinesAsync(database, tenantId, deliveryRequestId, cancellationToken);
        var progress = await DeliveryFulfillmentQueries.ProgressAsync(
            database,
            tenantId,
            [deliveryRequestId],
            cancellationToken);
        return View(delivery, lines, progress.GetValueOrDefault(deliveryRequestId));
    }
}

internal sealed record DeliveryFulfillmentProgress(
    PickTask? PickTask,
    IReadOnlyDictionary<Guid, decimal> PickedQuantities,
    IReadOnlyDictionary<Guid, decimal> PackedQuantities,
    bool PackingComplete,
    Shipment? Shipment = null,
    ProofOfDelivery? ShipmentProof = null);
