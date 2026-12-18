using Blazicons;
using System.Globalization;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components.Web;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels;

internal static class SalesPanelHelpers
{
    public static string Today(int days = 0) =>
        DateOnly.FromDateTime(DateTime.UtcNow.AddDays(days)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static bool TryDate(string raw, out DateOnly value) =>
        DateOnly.TryParse(raw.Trim(), CultureInfo.InvariantCulture, out value);

    public static bool TryPositive(string raw, out decimal value) =>
        decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value > 0;

    public static bool TryNonNegative(string raw, out decimal value) =>
        decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value >= 0;

    public static ApiProblem Missing(string field, string detail) =>
        new("WEB_VALIDATION_FAILED", detail, 0, new Dictionary<string, string> { [field] = detail });

    public static string ShortId(Guid? id) =>
        id is null ? "None" : id.Value.ToString()[..8];

    public static decimal RemainingToReserve(SalesOrderLine line) =>
        Math.Max(
            0,
            line.OrderedQuantity.Amount
            - line.ReservedQuantity.Amount
            - line.DeliveredQuantity.Amount
            - line.CancelledQuantity.Amount);

    public static string PriceSourceLabel(string source, Guid? referenceId) =>
        referenceId is null
            ? Display.Label(source)
            : $"{Display.Label(source)} · {ShortId(referenceId)}";

    public static void HandleRowKeyDown(KeyboardEventArgs e, Action select)
    {
        if (e.Key is " ")
        {
            select();
        }
    }

    public static async Task<List<StorageLocation>> EnsureLocationsAsync(
        ApiClient api,
        Dictionary<Guid, List<StorageLocation>> locations,
        Guid warehouseId)
    {
        if (locations.TryGetValue(warehouseId, out var cached))
        {
            return cached;
        }

        var result = await api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            return [];
        }

        locations[warehouseId] = result.Value;
        return result.Value;
    }

    public static string CustomerLabel(IReadOnlyList<BusinessPartner> partners, Guid customerId)
    {
        var partner = partners.FirstOrDefault(x => x.Id == customerId);
        return partner is null ? ShortId(customerId) : $"{partner.Code} · {partner.Name}";
    }

    public static string ItemLabel(IReadOnlyList<Item> items, Guid itemId)
    {
        var item = items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? "Unknown item" : $"{item.Code} · {item.Name}";
    }

    public static string WarehouseLabel(IReadOnlyList<Warehouse> warehouses, Guid warehouseId) =>
        warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? ShortId(warehouseId);

    public static string LocationLabel(IEnumerable<StorageLocation> locations, Guid locationId) =>
        locations.FirstOrDefault(x => x.Id == locationId)?.Code ?? ShortId(locationId);

    public static string OrderNumber(IReadOnlyList<SalesOrder> orders, Guid orderId) =>
        orders.FirstOrDefault(x => x.Id == orderId)?.OrderNumber ?? ShortId(orderId);

    public static string DeliveryNumber(IReadOnlyList<DeliveryRequest> deliveries, Guid deliveryId) =>
        deliveries.FirstOrDefault(x => x.Id == deliveryId)?.DeliveryRequestNumber ?? ShortId(deliveryId);

    public static string QuotationNumber(IReadOnlyList<Quotation> quotations, Guid quotationId) =>
        quotations.FirstOrDefault(x => x.Id == quotationId)?.QuotationNumber ?? ShortId(quotationId);

    public static string QuotationHref(Guid legalEntityId, Guid quotationId) =>
        $"/sales/quotations?entity={legalEntityId}&quotation={quotationId}";

    public static string OrderHref(SalesOrder order) =>
        $"/sales/orders?entity={order.LegalEntityId}&order={order.Id}";

    public static string DeliveryHref(DeliveryRequest delivery) =>
        $"/sales/deliveries?entity={delivery.LegalEntityId}&delivery={delivery.Id}";

    public static string InvoicesHref(Guid legalEntityId) =>
        $"/sales/invoices?entity={legalEntityId}";

    public static string AccountingInvoicesHref(Guid legalEntityId) =>
        $"/accounting/customer-invoices?entity={legalEntityId}";

    public static decimal ReturnedQuantity(IReadOnlyList<SalesReturn> returns, Guid deliveryLineId) =>
        returns
            .SelectMany(salesReturn => salesReturn.Lines)
            .Where(line => line.DeliveryRequestLineId == deliveryLineId)
            .Sum(line => line.Quantity.Amount);

    public static decimal ReturnableQuantity(IReadOnlyList<SalesReturn> returns, DeliveryRequestLine line) =>
        Math.Max(0, line.DeliveredQuantity.Amount - ReturnedQuantity(returns, line.Id));

    public static bool IsReturnable(IReadOnlyList<SalesReturn> returns, DeliveryRequest delivery) =>
        delivery.Status == "confirmed"
        && delivery.Lines.Any(line => ReturnableQuantity(returns, line) > 0);

    public static DeliveryRequest? LatestDeliveryFor(IReadOnlyList<DeliveryRequest> deliveries, Guid orderId) =>
        deliveries
            .Where(x => x.SalesOrderId == orderId)
            .OrderByDescending(x => x.ShipDate)
            .ThenByDescending(x => x.DeliveryRequestNumber, StringComparer.Ordinal)
            .FirstOrDefault();

    public static void AddDeliveryAndInvoice(
        List<DocumentFlow.Step> steps,
        Guid legalEntityId,
        DeliveryRequest? delivery,
        IReadOnlyList<CustomerInvoiceRequest> invoiceRequests)
    {
        if (delivery is null)
        {
            AddEmptyDeliveryTail(steps);
            return;
        }

        steps.Add(new("Delivery", delivery.DeliveryRequestNumber, Lucide.Truck, delivery.Status, DeliveryHref(delivery)));
        AddInvoiceStep(steps, legalEntityId, delivery, invoiceRequests);
    }

    public static void AddInvoiceStep(
        List<DocumentFlow.Step> steps,
        Guid legalEntityId,
        DeliveryRequest delivery,
        IReadOnlyList<CustomerInvoiceRequest> invoiceRequests)
    {
        var invoiceRequest = invoiceRequests.FirstOrDefault(x => x.DeliveryRequestId == delivery.Id);

        if (string.IsNullOrWhiteSpace(delivery.InvoiceNumber))
        {
            if (invoiceRequest is { Status: "failed" })
            {
                steps.Add(new("Invoice", invoiceRequest.FailureCode ?? "Failed", Lucide.Receipt, invoiceRequest.Status, InvoicesHref(legalEntityId)));
                return;
            }

            if (invoiceRequest is { Status: "requested" })
            {
                steps.Add(new("Invoice", "Requested", Lucide.Receipt, invoiceRequest.Status, InvoicesHref(legalEntityId)));
                return;
            }

            steps.Add(new("Invoice", "Not issued", Lucide.Receipt, Muted: true));
            return;
        }

        var status = invoiceRequest?.Status
            ?? invoiceRequests.FirstOrDefault(x => x.InvoiceNumber == delivery.InvoiceNumber)?.Status;
        steps.Add(new("Invoice", delivery.InvoiceNumber, Lucide.Receipt, status, AccountingInvoicesHref(legalEntityId)));
    }

    public static void AddEmptyDeliveryTail(List<DocumentFlow.Step> steps)
    {
        steps.Add(new("Delivery", "Not created", Lucide.Truck, Muted: true));
        steps.Add(new("Invoice", "Not issued", Lucide.Receipt, Muted: true));
    }
}
