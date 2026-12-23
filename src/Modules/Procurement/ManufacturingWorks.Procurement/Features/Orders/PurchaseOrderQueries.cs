using ManufacturingWorks.Contracts;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseOrderQueries
{
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    internal static decimal Remaining(PurchaseOrderLine line) =>
        Amounts.RoundQuantity(
            line.OrderedQuantity - line.ReceivedQuantity - line.CancelledQuantity - line.WaivedQuantity);

    internal static Task<PurchaseOrder?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken) =>
        database.PurchaseOrders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == purchaseOrderId,
                cancellationToken);

    internal static async Task<PurchaseOrder?> LockAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.purchase_orders
            WHERE tenant_id = {tenantId} AND id = {purchaseOrderId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.PurchaseOrders
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == purchaseOrderId,
                cancellationToken);
    }

    internal static Task<List<PurchaseOrderLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken) =>
        database.PurchaseOrderLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseOrderId == purchaseOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<List<PurchaseOrderLine>> LockLinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.purchase_order_lines
            WHERE tenant_id = {tenantId} AND purchase_order_id = {purchaseOrderId}
            ORDER BY line_number
            FOR UPDATE
            """,
            cancellationToken);

        return await database.PurchaseOrderLines
            .Where(x => x.TenantId == tenantId && x.PurchaseOrderId == purchaseOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
    }

    internal static string Snapshot(IEnumerable<PurchaseOrderLine> lines) =>
        JsonSerializer.Serialize(
            lines
                .OrderBy(x => x.LineNumber)
                .Select(x => new
                {
                    lineId = x.Id,
                    lineNumber = x.LineNumber,
                    x.ItemId,
                    x.Uom,
                    x.TaxCode,
                    orderedQuantity = x.OrderedQuantity,
                    receivedQuantity = x.ReceivedQuantity,
                    invoicedQuantity = x.InvoicedQuantity,
                    cancelledQuantity = x.CancelledQuantity,
                    waivedQuantity = x.WaivedQuantity,
                    x.UnitPrice,
                    x.PriceSource,
                    x.PriceReferenceId,
                    x.PromisedDate,
                }),
            SnapshotOptions);

    internal static PurchaseOrderView View(PurchaseOrder order, IEnumerable<PurchaseOrderLine> lines) => new(
        order.Id,
        order.Version,
        order.DocumentNumber,
        order.Status,
        order.LegalEntityId,
        order.SupplierId,
        order.Currency,
        new PurchaseOrderSourceView(order.SourceType, order.SourceDocumentId, order.SourceDocumentNumber),
        order.PaymentTermsCode,
        order.PromisedDate,
        Format.Money(order.OrderedTotal, order.Currency),
        order.ApprovalInstanceId,
        order.ApprovalInstanceNumber,
        order.RejectionReason,
        order.IssuedAt,
        order.ClosedAt,
        order.CreatedBy,
        order.CreatedAt,
        order.UpdatedAt,
        lines.OrderBy(x => x.LineNumber).Select(line => LineView(line, order.Currency)).ToList(),
        order.CounterpartLegalEntityId,
        order.IntercompanySalesOrderId,
        order.CloseReason);

    private sealed record SnapshotLine(
        Guid LineId,
        int LineNumber,
        Guid ItemId,
        string Uom,
        string TaxCode,
        decimal OrderedQuantity,
        decimal ReceivedQuantity,
        decimal InvoicedQuantity,
        decimal CancelledQuantity,
        decimal WaivedQuantity,
        decimal UnitPrice,
        string PriceSource,
        Guid? PriceReferenceId,
        DateOnly PromisedDate);

    internal static PurchaseOrderVersionHistoryView VersionHistory(
        PurchaseOrder order,
        IReadOnlyList<PurchaseOrderVersion> versions) => new(
        order.Id,
        order.DocumentNumber,
        versions
            .OrderBy(x => x.Version)
            .Select(version => new PurchaseOrderVersionView(
                version.Version,
                version.Status,
                version.Reason,
                version.ActorUserId,
                version.CreatedAt,
                (JsonSerializer.Deserialize<List<SnapshotLine>>(version.LinesJson, SnapshotOptions) ?? [])
                    .OrderBy(x => x.LineNumber)
                    .Select(line => new PurchaseOrderLineView(
                        line.LineId,
                        line.LineNumber,
                        line.ItemId,
                        line.Uom,
                        line.TaxCode,
                        Format.Quantity(line.OrderedQuantity, line.Uom),
                        Format.Quantity(line.ReceivedQuantity, line.Uom),
                        Format.Quantity(line.InvoicedQuantity, line.Uom),
                        Format.Quantity(line.CancelledQuantity, line.Uom),
                        Format.Quantity(line.WaivedQuantity, line.Uom),
                        Format.Quantity(
                            Amounts.RoundQuantity(line.OrderedQuantity - line.ReceivedQuantity - line.CancelledQuantity - line.WaivedQuantity),
                            line.Uom),
                        Format.Money(line.UnitPrice, order.Currency),
                        line.PriceSource,
                        line.PriceReferenceId,
                        line.PromisedDate))
                    .ToList()))
            .ToList());

    private static PurchaseOrderLineView LineView(PurchaseOrderLine line, string orderCurrency) => new(
        line.Id,
        line.LineNumber,
        line.ItemId,
        line.Uom,
        line.TaxCode,
        Format.Quantity(line.OrderedQuantity, line.Uom),
        Format.Quantity(line.ReceivedQuantity, line.Uom),
        Format.Quantity(line.InvoicedQuantity, line.Uom),
        Format.Quantity(line.CancelledQuantity, line.Uom),
        Format.Quantity(line.WaivedQuantity, line.Uom),
        Format.Quantity(Remaining(line), line.Uom),
        Format.Money(line.UnitPrice, orderCurrency),
        line.PriceSource,
        line.PriceReferenceId,
        line.PromisedDate);

    internal static async Task<PurchaseOrderView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken)
    {
        var order = await FindAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        var lines = await LinesAsync(database, tenantId, purchaseOrderId, cancellationToken);
        return View(order, lines);
    }
}
