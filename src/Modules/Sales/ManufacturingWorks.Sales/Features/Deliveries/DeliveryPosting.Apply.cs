using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Sales;

internal static partial class DeliveryPosting
{
    internal static async Task<(CustomerInvoicePreparation InvoicePreparation, ConfirmedDeliveryEvent ConfirmedEvent)> FinalizeConfirmedDeliveryAsync(
        SalesDbContext database,
        IStockReservations reservations,
        IItemCatalog items,
        ICustomerCreditSettings creditSettings,
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid actorUserId,
        DateTimeOffset now,
        DateTimeOffset goodsIssueAt,
        SalesOrder order,
        DeliveryRequest delivery,
        List<DeliveryRequestLine> deliveryLines,
        List<SalesOrderLine> currentOrderLines,
        Dictionary<Guid, decimal> deliveredByOrderLine,
        Guid stockPostingId,
        string stockPostingNumber,
        CancellationToken cancellationToken,
        string? targetStatus = null)
    {
        var refreshedProjection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            currentOrderLines,
            cancellationToken);
        currentOrderLines = refreshedProjection.Lines.ToList();
        var orderLineById = currentOrderLines.ToDictionary(x => x.Id);

        foreach (var (orderLineId, deliveredIncrement) in deliveredByOrderLine)
        {
            var line = orderLineById[orderLineId];
            var deliveredQuantity = Amounts.RoundQuantity(line.DeliveredQuantity + deliveredIncrement);
            var updatedLine = line with
            {
                DeliveredQuantity = deliveredQuantity,
                BackorderQuantity = Math.Max(
                    0,
                    Amounts.RoundQuantity(
                        line.OrderedQuantity
                        - line.ReservedQuantity
                        - deliveredQuantity
                        - line.CancelledQuantity))
            };

            SalesReservations.UpdateLine(database, updatedLine);
            orderLineById[orderLineId] = updatedLine;
        }

        var updatedOrderLines = orderLineById.Values.ToList();
        var nextStatus = OrderLifecycle.AfterFulfillment(updatedOrderLines, order.Status);

        if (nextStatus != order.Status)
        {
            OrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        var entity = await legalEntities.Get(delivery.LegalEntityId, cancellationToken);
        var goodsIssueDate = Format.BusinessDate(entity.TimeZone, goodsIssueAt);
        var invoicePreparation = await CustomerInvoiceWorkflow.PrepareAsync(
            items,
            creditSettings,
            tenantId,
            actorUserId,
            now,
            goodsIssueDate,
            goodsIssueDate,
            order,
            delivery,
            deliveryLines,
            null,
            null,
            cancellationToken);
        await CustomerInvoiceWorkflow.PersistRequestedAsync(
            database,
            invoicePreparation,
            replaceExisting: false,
            cancellationToken);

        var updatedDelivery = delivery with
        {
            Version = delivery.Version + 1,
            Status = targetStatus ?? DeliveryRequestStatuses.Confirmed,
            ConfirmedAt = now,
            GoodsIssueAt = goodsIssueAt,
            GoodsIssueDate = goodsIssueDate,
            StockPostingId = stockPostingId,
            StockPostingNumber = stockPostingNumber,
            InvoiceDate = invoicePreparation.Request.InvoiceDate,
            UpdatedAt = now
        };

        database.Entry(delivery).CurrentValues.SetValues(updatedDelivery);

        var confirmedEvent = new ConfirmedDeliveryEvent(
            delivery.Id,
            delivery.DocumentNumber,
            order.Id,
            order.DocumentNumber,
            delivery.LegalEntityId,
            order.CustomerId,
            delivery.WarehouseId,
            delivery.ShipDate,
            stockPostingId,
            stockPostingNumber,
            now,
            goodsIssueAt,
            goodsIssueDate,
            deliveryLines.ToList());

        return (invoicePreparation, confirmedEvent);
    }

    private static void ValidateInstructionLength(string? value, int maxLength, string field)
    {
        if (value is not null && value.Length > maxLength)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_INSTRUCTION_INVALID,
                $"{field} must not exceed {maxLength} characters.",
                field,
                $"At most {maxLength} characters.");
        }
    }
}
