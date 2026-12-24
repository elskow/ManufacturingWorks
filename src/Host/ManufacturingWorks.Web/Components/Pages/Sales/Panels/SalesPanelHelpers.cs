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

    public static bool TryDiscount(string raw, out decimal value) =>
        TryNonNegative(raw, out value) && value <= 100m;

    public static string DiscountLabel(string value) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? $"{parsed:0.##}%"
            : "—";

    public static string MaxDiscountLabel(string value) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            ? $"{parsed:0.####}%"
            : value;

    public static async Task<List<string>> UomOptionsAsync(
        ApiClient api,
        Dictionary<string, List<UomConversion>> cache,
        Item item)
    {
        var options = new List<string>();

        if (!string.IsNullOrWhiteSpace(item.BaseUom))
        {
            options.Add(item.BaseUom);
        }

        if (string.IsNullOrWhiteSpace(item.BaseUom))
        {
            return options;
        }

        if (!cache.TryGetValue(item.BaseUom, out var conversions))
        {
            var result = await api.GetAllAsync<UomConversion>($"uoms/{Uri.EscapeDataString(item.BaseUom)}/conversions");
            conversions = result.Ok && result.Value is not null ? result.Value : [];
            cache[item.BaseUom] = conversions;
        }

        foreach (var conversion in conversions.Where(x => x.ItemId == item.Id))
        {
            if (options.Contains(conversion.ToUom, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(conversion.ToUom))
            {
                options.Add(conversion.ToUom);
            }
        }

        return options;
    }

    public static ApiProblem Missing(string field, string detail) =>
        new("WEB_VALIDATION_FAILED", detail, 0, new Dictionary<string, string> { [field] = detail });

    public static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    public static decimal RemainingToReserve(SalesOrderLine line) =>
        Math.Max(
            0,
            line.OrderedQuantity.Amount
            - line.ReservedQuantity.Amount
            - line.DeliveredQuantity.Amount
            - line.CancelledQuantity.Amount);

    public static string PriceSourceLabel(
        string source,
        Guid? referenceId,
        string? priceListCode = null,
        QuantityValue? priceBreakMinimumQuantity = null)
    {
        var label = referenceId is null
            ? Display.Label(source)
            : $"{Display.Label(source)} · {ShortId(referenceId)}";

        if (!string.IsNullOrWhiteSpace(priceListCode))
        {
            label = $"{label} · {priceListCode}";
        }

        if (priceBreakMinimumQuantity is not null)
        {
            label = $"{label} · {UiText.T("break {0}+ {1}", priceBreakMinimumQuantity.Amount.ToString("0.######", CultureInfo.InvariantCulture), priceBreakMinimumQuantity.Uom)}";
        }

        return label;
    }

    public static void HandleRowKeyDown(KeyboardEventArgs e, Action select)
    {
        if (e.Key is " ")
        {
            select();
        }
    }

    public static bool IsLotTracked(Item? item) =>
        string.Equals(item?.TrackingPolicy, "lot", StringComparison.OrdinalIgnoreCase);

    public static bool IsSerialTracked(Item? item) =>
        string.Equals(item?.TrackingPolicy, "serial", StringComparison.OrdinalIgnoreCase);

    public static string StockOptionLabel(StockOption option)
    {
        var expiry = option.ExpiresAt is { } expiresAt
            ? expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : UiText.T("No expiry");
        var suffix = option.IsReserved ? UiText.T("reserved") : UiText.T("available {0}", Display.Number(option.Available));
        return $"{option.Code} · {expiry} · {suffix}";
    }

    public static string SerialOptionLabel(StockOption option)
    {
        var suffix = option.IsReserved ? UiText.T("reserved") : UiText.T("available {0}", Display.Number(option.Available));
        return $"{option.Code} · {suffix}";
    }

    public static async Task<StockOptionResult> LoadStockOptionsAsync(
        ApiClient api,
        Guid legalEntityId,
        Item item,
        Guid warehouseId,
        Guid storageLocationId,
        Guid? reservedLotId = null,
        Guid? reservedSerialId = null)
    {
        var lotTracked = IsLotTracked(item);
        var serialTracked = IsSerialTracked(item);

        if (!lotTracked && !serialTracked)
        {
            return new StockOptionResult([], [], null);
        }

        var path = $"stock-availability?legalEntityId={legalEntityId}&itemId={item.Id}"
            + $"&warehouseId={warehouseId}&storageLocationId={storageLocationId}";
        var result = await api.GetAllAsync<StockAvailabilityRow>(path);

        if (!result.Ok || result.Value is null)
        {
            return new StockOptionResult([], [], result.Problem?.Message ?? UiText.T("Stock availability could not be loaded."));
        }

        if (lotTracked)
        {
            var lots = result.Value
                .Where(row => row.LotId is not null && row.Available.Amount > 0)
                .GroupBy(row => row.LotId!.Value)
                .Select(group =>
                {
                    var first = group.First();
                    return new StockOption(
                        first.LotId!.Value,
                        string.IsNullOrWhiteSpace(first.LotCode) ? first.LotId.Value.ToString()[..8] : first.LotCode!,
                        first.LotExpiresAt,
                        group.Sum(row => row.Available.Amount),
                        false);
                })
                .OrderBy(option => option.ExpiresAt ?? DateTimeOffset.MaxValue)
                .ThenBy(option => option.Code, StringComparer.Ordinal)
                .ToList();

            if (reservedLotId is { } reserved && lots.All(option => option.Id != reserved))
            {
                var known = (await api.GetLotsAsync(item.Id)).FirstOrDefault(lot => lot.Id == reserved);

                if (known is not null)
                {
                    lots.Insert(0, new StockOption(known.Id, known.Code, known.ExpiresAt, 0m, true));
                }
            }

            return new StockOptionResult(lots, [], null);
        }

        var serials = result.Value
            .Where(row => row.SerialId is not null && row.Available.Amount > 0)
            .GroupBy(row => row.SerialId!.Value)
            .Select(group =>
            {
                var first = group.First();
                return new StockOption(
                    first.SerialId!.Value,
                    string.IsNullOrWhiteSpace(first.SerialCode) ? first.SerialId.Value.ToString()[..8] : first.SerialCode!,
                    null,
                    group.Sum(row => row.Available.Amount),
                    false);
            })
            .OrderBy(option => option.Code, StringComparer.Ordinal)
            .ToList();

        if (reservedSerialId is { } reservedSerial && serials.All(option => option.Id != reservedSerial))
        {
            var known = (await api.GetSerialsAsync(item.Id)).FirstOrDefault(serial => serial.Id == reservedSerial);

            if (known is not null)
            {
                serials.Insert(0, new StockOption(known.Id, known.Code, null, 0m, true));
            }
        }

        return new StockOptionResult([], serials, null);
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
        return item is null ? UiText.T("Unknown item") : $"{item.Code} · {item.Name}";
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
        delivery.Status is "confirmed" or "delivered"
        && delivery.Lines.Any(line => ReturnableQuantity(returns, line) > 0);

    public static string PickPackProgress(DeliveryRequest delivery)
    {
        var required = delivery.Lines.Sum(line => line.RequestedQuantity.Amount);
        var picked = delivery.Lines.Sum(line => line.PickedQuantity.Amount);
        var packed = delivery.Lines.Sum(line => line.PackedQuantity.Amount);
        return UiText.T("Pick {0}/{1} · Pack {2}/{3}", picked.ToString("0.##", CultureInfo.InvariantCulture), required.ToString("0.##", CultureInfo.InvariantCulture), packed.ToString("0.##", CultureInfo.InvariantCulture), required.ToString("0.##", CultureInfo.InvariantCulture));
    }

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

        steps.Add(new(UiText.T("Delivery"), delivery.DeliveryRequestNumber, Lucide.Truck, delivery.Status, DeliveryHref(delivery)));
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
                steps.Add(new(UiText.T("Invoice"), invoiceRequest.FailureCode ?? UiText.T("Failed"), Lucide.Receipt, invoiceRequest.Status, InvoicesHref(legalEntityId)));
                return;
            }

            if (invoiceRequest is { Status: "requested" })
            {
                steps.Add(new(UiText.T("Invoice"), UiText.T("Requested"), Lucide.Receipt, invoiceRequest.Status, InvoicesHref(legalEntityId)));
                return;
            }

            steps.Add(new(UiText.T("Invoice"), UiText.T("Invoice.NotIssued"), Lucide.Receipt, Muted: true));
            return;
        }

        var status = invoiceRequest?.Status
            ?? invoiceRequests.FirstOrDefault(x => x.InvoiceNumber == delivery.InvoiceNumber)?.Status;
        steps.Add(new(UiText.T("Invoice"), delivery.InvoiceNumber, Lucide.Receipt, status, AccountingInvoicesHref(legalEntityId)));
    }

    public static void AddEmptyDeliveryTail(List<DocumentFlow.Step> steps)
    {
        steps.Add(new(UiText.T("Delivery"), UiText.T("Not created"), Lucide.Truck, Muted: true));
        steps.Add(new(UiText.T("Invoice"), UiText.T("Invoice.NotIssued"), Lucide.Receipt, Muted: true));
    }
}

internal sealed record StockOption(
    Guid Id,
    string Code,
    DateTimeOffset? ExpiresAt,
    decimal Available,
    bool IsReserved);

internal sealed record StockOptionResult(
    IReadOnlyList<StockOption> Lots,
    IReadOnlyList<StockOption> Serials,
    string? Problem);

public sealed record ReserveSelection(
    Guid SalesOrderLineId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId);
