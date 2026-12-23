using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class SalesOrderQueries
{
    private static readonly HashSet<string> Statuses = new(StringComparer.Ordinal)
    {
        SalesOrderStatuses.Draft,
        SalesOrderStatuses.Confirmed,
        SalesOrderStatuses.PartiallyReserved,
        SalesOrderStatuses.Reserved,
        SalesOrderStatuses.PartiallyDelivered,
        SalesOrderStatuses.Delivered,
        SalesOrderStatuses.PartiallyInvoiced,
        SalesOrderStatuses.Invoiced,
        SalesOrderStatuses.Completed,
        SalesOrderStatuses.Rejected,
        SalesOrderStatuses.Cancelled,
    };

    internal static Task<SalesOrder?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesOrderId,
        CancellationToken cancellationToken) =>
        database.SalesOrders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == salesOrderId,
                cancellationToken);

    internal static async Task<SalesOrder> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.sales_orders
            WHERE tenant_id = {tenantId} AND id = {salesOrderId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.SalesOrders
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == salesOrderId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales order matches the identifier.");
    }

    internal static Task<List<SalesOrderLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesOrderId,
        CancellationToken cancellationToken) =>
        database.SalesOrderLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SalesOrderId == salesOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static Task<List<SalesOrderLine>> TrackedLinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesOrderId,
        CancellationToken cancellationToken) =>
        database.SalesOrderLines
            .Where(x => x.TenantId == tenantId && x.SalesOrderId == salesOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<List<SalesOrderLine>> LockLinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.sales_order_lines
            WHERE tenant_id = {tenantId} AND sales_order_id = {salesOrderId}
            ORDER BY line_number
            FOR UPDATE
            """,
            cancellationToken);

        return await database.SalesOrderLines
            .Where(x => x.TenantId == tenantId && x.SalesOrderId == salesOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
    }

    internal static void EnsureStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return;
        }

        if (!Statuses.Contains(status.Trim()))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "status is not a sales order status.",
                new Dictionary<string, string> { ["status"] = status });
        }
    }

    internal static SalesOrderView View(SalesOrder order, IEnumerable<SalesOrderLine> lines) => new(
        order.Id,
        order.DocumentNumber,
        order.LegalEntityId,
        order.CustomerId,
        order.SourceQuotationId,
        order.Status,
        order.OrderDate,
        order.RequestedDeliveryDate,
        order.Currency,
        Format.Money(order.TotalAmount, order.Currency),
        order.CreditDecision is null
            ? null
            : new CreditCheckView(
                order.CreditExposure is { } exposure
                    ? Format.Money(exposure, order.Currency)
                    : null,
                order.CreditLimit is { } limit
                    ? Format.Money(limit, order.Currency)
                    : null,
                order.CreditDecision,
                order.CreditObservedAt),
        order.CreditOverrideActorId,
        order.CreditOverrideReason,
        order.CancellationReason,
        order.RejectionReason,
        order.ConfirmedAt,
        order.CancelledAt,
        order.RejectedAt,
        order.CreatedBy,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new SalesOrderLineView(
                line.Id,
                line.LineNumber,
                line.SourceQuotationLineId,
                line.ItemId,
                line.WarehouseId,
                line.StorageLocationId,
                line.LotId,
                line.SerialId,
                line.Uom,
                line.RequiredDate,
                Format.Quantity(line.OrderedQuantity, line.Uom),
                Format.Quantity(line.ReservedQuantity, line.Uom),
                Format.Quantity(line.DeliveredQuantity, line.Uom),
                Format.Quantity(line.InvoicedQuantity, line.Uom),
                Format.Quantity(line.ReturnedQuantity, line.Uom),
                Format.Quantity(line.CancelledQuantity, line.Uom),
                Format.Quantity(line.BackorderQuantity, line.Uom),
                Format.Money(line.InvoicedAmount, line.Currency),
                Format.Money(line.UnitPrice, line.Currency),
                line.PriceSource,
                line.PriceReferenceId,
                line.PriceListCode,
                line.PriceBreakMinimumQuantity is { } breakMinimum ? Format.Quantity(breakMinimum, line.Uom) : null,
                line.DiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.AppliedMaxDiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.DiscountOverrideActorId,
                line.DiscountOverrideReason,
                line.Currency,
                Format.Money(line.LineAmount, line.Currency)))
            .ToList(),
        order.Version,
        order.CounterpartLegalEntityId,
        order.IntercompanyPurchaseOrderId,
        order.CustomerPurchaseOrderNumber,
        order.CustomerPurchaseOrderDate,
        SalesShipTo.View(
            order.ShipToName,
            order.ShipToLine1,
            order.ShipToLine2,
            order.ShipToCity,
            order.ShipToPostalCode,
            order.ShipToCountryCode,
            order.ShipToContactName,
            order.ShipToContactEmail,
            order.ShipToContactPhone));

    internal static async Task<SalesOrderView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesOrderId,
        CancellationToken cancellationToken)
    {
        var order = await FindAsync(database, tenantId, salesOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales order matches the identifier.");

        var lines = await LinesAsync(database, tenantId, salesOrderId, cancellationToken);
        return View(order, lines);
    }
}
