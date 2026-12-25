using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal sealed record ReverseGoodsReceiptRequest(string Reason);

internal static partial class GoodsReceiptsEndpoints
{
    internal static async Task<IResult> Reverse(
        Guid goodsReceiptId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        ReverseGoodsReceiptRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var reason = Format.Text(body.Reason, "reason", 500, true);
        request.IdempotencyKey();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.goods_receipts
            WHERE tenant_id = {tenantId} AND id = {goodsReceiptId}
            FOR UPDATE
            """,
            cancellationToken);

        var lockedReceipt = await database.GoodsReceipts
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == goodsReceiptId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No goods receipt matches the identifier.");

        await scopeAuthorizer.DemandWarehouse(
            ProcurementPermissions.ReceiptPost,
            lockedReceipt.WarehouseId,
            cancellationToken);

        var receiptLines = await database.GoodsReceiptLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.GoodsReceiptId == goodsReceiptId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

        if (lockedReceipt.Status == GoodsReceiptStatuses.Reversed)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Results.Ok(GoodsReceiptQueries.View(lockedReceipt, receiptLines));
        }

        if (lockedReceipt.Status != GoodsReceiptStatuses.Posted)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A goods receipt in {lockedReceipt.Status} cannot be reversed.",
                new Dictionary<string, string> { ["status"] = lockedReceipt.Status });
        }

        var order = await PurchaseOrderQueries.LockAsync(
            database,
            tenantId,
            lockedReceipt.PurchaseOrderId,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No purchase order matches the identifier.");

        var orderLines = await PurchaseOrderQueries.LockLinesAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);
        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var acceptedByOrderLine = new Dictionary<Guid, decimal>();
        var movementLines = new List<StockMovementLine>();

        foreach (var line in receiptLines)
        {
            var accepted = Amounts.RoundQuantity(line.Quantity - line.RejectedQuantity);

            if (accepted <= 0m)
            {
                continue;
            }

            if (!orderLineById.ContainsKey(line.PurchaseOrderLineId))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The purchase order line does not belong to this purchase order.",
                    new Dictionary<string, string> { ["purchaseOrderLineId"] = line.PurchaseOrderLineId.ToString() });
            }

            acceptedByOrderLine[line.PurchaseOrderLineId] = Amounts.RoundQuantity(
                acceptedByOrderLine.GetValueOrDefault(line.PurchaseOrderLineId) + accepted);

            if (line.SerialIds.Length == 0)
            {
                movementLines.Add(new StockMovementLine(
                    line.ItemId,
                    accepted,
                    line.Uom,
                    lockedReceipt.WarehouseId,
                    line.StorageLocationId,
                    line.UnitCost,
                    line.LotId,
                    LandedCostAmount: line.LandedCostAmount > 0 ? line.LandedCostAmount : null,
                    Ownership: line.Ownership,
                    OwnerPartyId: line.OwnerPartyId));
                continue;
            }

            var serialLanded = line.LandedCostAmount > 0
                ? Amounts.RoundMoney(line.LandedCostAmount / line.SerialIds.Length)
                : 0m;
            var allocatedLanded = 0m;

            foreach (var (serialId, serialIndex) in line.SerialIds.Select((id, index) => (id, index)))
            {
                var landed = serialLanded;

                if (serialIndex == line.SerialIds.Length - 1)
                {
                    landed = Amounts.RoundMoney(line.LandedCostAmount - allocatedLanded);
                }

                allocatedLanded = Amounts.RoundMoney(allocatedLanded + landed);
                movementLines.Add(new StockMovementLine(
                    line.ItemId,
                    1m,
                    line.Uom,
                    lockedReceipt.WarehouseId,
                    line.StorageLocationId,
                    line.UnitCost,
                    line.LotId,
                    serialId,
                    LandedCostAmount: landed > 0 ? landed : null,
                    Ownership: line.Ownership,
                    OwnerPartyId: line.OwnerPartyId));
            }
        }

        var invoicedByOrderLine = await database.PurchaseOrderInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseOrderId == order.Id)
            .GroupBy(x => x.PurchaseOrderLineId)
            .Select(group => new { PurchaseOrderLineId = group.Key, Quantity = group.Sum(x => x.Quantity) })
            .ToDictionaryAsync(
                x => x.PurchaseOrderLineId,
                x => Amounts.RoundQuantity(x.Quantity),
                cancellationToken);

        foreach (var (orderLineId, accepted) in acceptedByOrderLine)
        {
            var orderLine = orderLineById[orderLineId];
            var remainingReceived = Amounts.RoundQuantity(orderLine.ReceivedQuantity - accepted);
            var invoiced = invoicedByOrderLine.GetValueOrDefault(orderLineId);

            if (remainingReceived < invoiced)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                    "The invoiced quantity exceeds the remaining received quantity after reversal.",
                    new Dictionary<string, string>
                    {
                        ["purchaseOrderLineId"] = orderLineId.ToString(),
                        ["receivedQuantity"] = remainingReceived.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["invoicedQuantity"] = invoiced.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }
        }

        var movement = await stockMovements.PostGoodsReceiptReversal(
            new StockMovementRequest(
                $"procurement:gr_reverse:{lockedReceipt.Id}",
                lockedReceipt.LegalEntityId,
                new DocumentReference("Procurement", "goods_receipt", lockedReceipt.Id)
                {
                    DocumentNumber = lockedReceipt.Number
                },
                movementLines,
                lockedReceipt.Number),
            cancellationToken);

        foreach (var (orderLineId, accepted) in acceptedByOrderLine)
        {
            var orderLine = orderLineById[orderLineId];
            var updatedLine = orderLine with
            {
                ReceivedQuantity = Math.Max(0m, Amounts.RoundQuantity(orderLine.ReceivedQuantity - accepted))
            };
            database.Entry(orderLine).CurrentValues.SetValues(updatedLine);
            orderLineById[orderLineId] = updatedLine;
        }

        var nextStatus = order.Status;

        if (order.Status is PurchaseOrderStatuses.FullyReceived or PurchaseOrderStatuses.PartiallyReceived)
        {
            nextStatus = orderLineById.Values.All(x => x.ReceivedQuantity <= 0m)
                ? PurchaseOrderStatuses.Issued
                : PurchaseOrderStatuses.PartiallyReceived;
        }

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            UpdatedAt = now
        };
        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        var updatedReceipt = lockedReceipt with { Status = GoodsReceiptStatuses.Reversed };
        database.Entry(lockedReceipt).CurrentValues.SetValues(updatedReceipt);

        var eventId = Guid.NewGuid();
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "GoodsReceiptReversed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    goodsReceiptId = updatedReceipt.Id,
                    purchaseOrderId = order.Id,
                    legalEntityId = updatedReceipt.LegalEntityId,
                    reversalStockPostingId = movement.PostingId,
                    reason
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "reversed",
                "GoodsReceipt",
                updatedReceipt.Id,
                updatedReceipt.LegalEntityId,
                null,
                new
                {
                    updatedReceipt.Number,
                    updatedReceipt.PurchaseOrderId,
                    updatedReceipt.StockPostingId,
                    reversalStockPostingId = movement.PostingId,
                    status = updatedReceipt.Status,
                    reason,
                    lineCount = receiptLines.Count,
                    quantity = Amounts.RoundQuantity(receiptLines.Sum(x => x.Quantity - x.RejectedQuantity))
                }),
            cancellationToken);

        return Results.Ok(GoodsReceiptQueries.View(updatedReceipt, receiptLines));
    }
}
