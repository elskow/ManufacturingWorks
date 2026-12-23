using System.Globalization;
using System.Net;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Sales;

internal static class SalesDocuments
{
    internal static string QuotationDocument(
        Quotation quotation,
        QuotationRevision revision,
        IReadOnlyList<QuotationRevisionLine> lines,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? customer,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var builder = new StringBuilder();
        Begin(builder, $"Quotation {quotation.DocumentNumber}");
        AppendHeader(
            builder,
            "Quotation",
            quotation.DocumentNumber,
            quotation.Status,
            quotation.Version,
            "Quotation — not a tax invoice. Tax is determined on the customer invoice.");
        AppendParties(builder, legalEntity, "Customer", quotation.CustomerId, customer);
        AppendFacts(
            builder,
            ("Quotation date", Date(quotation.QuotationDate)),
            ("Requested delivery", Date(quotation.RequestedDeliveryDate)),
            ("Valid until", Date(quotation.ValidityEndDate)),
            ("Revision", revision.RevisionNumber.ToString(CultureInfo.InvariantCulture)),
            ("Accepted at", Timestamp(quotation.AcceptedAt)),
            ("Rejected at", Timestamp(quotation.RejectedAt)),
            ("Rejection reason", quotation.RejectionReason));
        builder.AppendLine("<h2>Quotation lines</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine("<thead><tr><th>#</th><th>Item code</th><th>Item name</th><th>UOM</th><th class=\"num\">Quantity</th><th class=\"num\">Unit price</th><th class=\"num\">Discount</th><th class=\"num\">Line amount</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var line in lines.OrderBy(x => x.LineNumber))
        {
            builder.AppendLine("<tr>");
            builder.Append("<td class=\"num\">").Append(line.LineNumber.ToString(CultureInfo.InvariantCulture)).AppendLine("</td>");
            AppendItemCells(builder, line.ItemId, items);
            builder.Append("<td>").Append(Encode(line.Uom)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Quantity(line.Quantity, line.Uom))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.UnitPrice, line.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Discount(line.DiscountPercent))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.LineAmount, line.Currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
        AppendTotal(builder, "Quotation total", quotation.TotalAmount, quotation.Currency);
        AppendSignatures(builder, "Prepared by", "Customer acceptance");
        End(builder);
        return builder.ToString();
    }

    internal static string SalesOrderDocument(
        SalesOrder order,
        IReadOnlyList<SalesOrderLine> lines,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? customer,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var builder = new StringBuilder();
        Begin(builder, $"Sales order {order.DocumentNumber}");
        AppendHeader(
            builder,
            "Sales order",
            order.DocumentNumber,
            order.Status,
            order.Version,
            "Sales order — not a tax invoice. Tax is determined on the customer invoice.");
        AppendParties(builder, legalEntity, "Customer", order.CustomerId, customer);
        AppendFacts(
            builder,
            ("Order date", Date(order.OrderDate)),
            ("Requested delivery", Date(order.RequestedDeliveryDate)),
            ("Customer PO", order.CustomerPurchaseOrderNumber),
            ("Customer PO date", Date(order.CustomerPurchaseOrderDate)),
            ("Ship-to", OrderShipTo(order)),
            ("Confirmed at", Timestamp(order.ConfirmedAt)),
            ("Cancelled at", Timestamp(order.CancelledAt)),
            ("Cancellation reason", order.CancellationReason),
            ("Rejected at", Timestamp(order.RejectedAt)),
            ("Rejection reason", order.RejectionReason));
        builder.AppendLine("<h2>Order lines</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine("<thead><tr><th>#</th><th>Item code</th><th>Item name</th><th>UOM</th><th class=\"num\">Ordered</th><th class=\"num\">Delivered</th><th class=\"num\">Returned</th><th class=\"num\">Unit price</th><th class=\"num\">Discount</th><th class=\"num\">Line amount</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var line in lines.OrderBy(x => x.LineNumber))
        {
            builder.AppendLine("<tr>");
            builder.Append("<td class=\"num\">").Append(line.LineNumber.ToString(CultureInfo.InvariantCulture)).AppendLine("</td>");
            AppendItemCells(builder, line.ItemId, items);
            builder.Append("<td>").Append(Encode(line.Uom)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Quantity(line.OrderedQuantity, line.Uom))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Quantity(line.DeliveredQuantity, line.Uom))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Quantity(line.ReturnedQuantity, line.Uom))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.UnitPrice, line.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Discount(line.DiscountPercent))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.LineAmount, line.Currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
        AppendTotal(builder, "Order total", order.TotalAmount, order.Currency);
        AppendSignatures(builder, "Prepared by", "Customer acknowledgement");
        End(builder);
        return builder.ToString();
    }

    internal static string DeliveryNote(
        DeliveryRequest delivery,
        IReadOnlyList<DeliveryRequestLine> lines,
        SalesOrder? order,
        IReadOnlyDictionary<Guid, SalesOrderLine> orderLines,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? customer,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var builder = new StringBuilder();
        Begin(builder, $"Delivery note {delivery.DocumentNumber}");
        AppendHeader(
            builder,
            "Delivery note",
            delivery.DocumentNumber,
            delivery.Status,
            delivery.Version,
            "Delivery note — not a tax invoice.");
        AppendParties(builder, legalEntity, "Customer", order?.CustomerId ?? Guid.Empty, customer);
        AppendFacts(
            builder,
            ("Sales order", order?.DocumentNumber ?? delivery.SalesOrderId.ToString()),
            ("Ship date", Date(delivery.ShipDate)),
            ("Goods issue date", Date(delivery.GoodsIssueDate)),
            ("Goods issue at", Timestamp(delivery.GoodsIssueAt)),
            ("Invoice number", delivery.InvoiceNumber),
            ("Invoice date", Date(delivery.InvoiceDate)),
            ("Stock posting", delivery.StockPostingNumber),
            ("Ship-to", DeliveryShipTo(delivery, order)));
        if (!string.IsNullOrWhiteSpace(delivery.Carrier)
            || !string.IsNullOrWhiteSpace(delivery.TrackingNumber)
            || !string.IsNullOrWhiteSpace(delivery.SpecialHandling)
            || !string.IsNullOrWhiteSpace(delivery.ShippingInstructions))
        {
            builder.AppendLine("<h2>Delivery instructions</h2>");
            AppendFacts(
                builder,
                ("Carrier", delivery.Carrier),
                ("Tracking number", delivery.TrackingNumber),
                ("Special handling", delivery.SpecialHandling));
            if (!string.IsNullOrWhiteSpace(delivery.ShippingInstructions))
            {
                builder.Append("<p class=\"instructions\">").Append(Encode(delivery.ShippingInstructions)).AppendLine("</p>");
            }
        }
        builder.AppendLine("<h2>Delivery lines</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine("<thead><tr><th>#</th><th>Item code</th><th>Item name</th><th>UOM</th><th class=\"num\">Ordered</th><th class=\"num\">Requested</th><th class=\"num\">Delivered</th><th class=\"num\">Unit price</th><th class=\"num\">Discount</th><th class=\"num\">Line amount</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var line in lines.OrderBy(x => x.LineNumber))
        {
            builder.AppendLine("<tr>");
            builder.Append("<td class=\"num\">").Append(line.LineNumber.ToString(CultureInfo.InvariantCulture)).AppendLine("</td>");
            AppendItemCells(builder, line.ItemId, items);
            builder.Append("<td>").Append(Encode(line.Uom)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(orderLines.TryGetValue(line.SalesOrderLineId, out var orderLine) ? Quantity(orderLine.OrderedQuantity, line.Uom) : "—")).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Quantity(line.RequestedQuantity, line.Uom))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Quantity(line.DeliveredQuantity, line.Uom))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.UnitPrice, line.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Discount(line.DiscountPercent))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.LineAmount, line.Currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
        if (lines.Count > 0)
        {
            var currency = lines[0].Currency;
            AppendTotal(builder, "Delivery value", lines.Sum(x => x.LineAmount), currency);
        }
        AppendSignatures(builder, "Delivered by", "Received by");
        End(builder);
        return builder.ToString();
    }

    internal static string ReturnNote(
        SalesReturn salesReturn,
        IReadOnlyList<SalesReturnLine> lines,
        SalesOrder? order,
        DeliveryRequest? delivery,
        IReadOnlyDictionary<Guid, SalesOrderLine> orderLines,
        IReadOnlyDictionary<Guid, DeliveryRequestLine> deliveryLines,
        LegalEntitySnapshot legalEntity,
        BusinessPartnerSnapshot? customer,
        IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        var builder = new StringBuilder();
        Begin(builder, $"Return note {salesReturn.DocumentNumber}");
        AppendHeader(
            builder,
            "Return note",
            salesReturn.DocumentNumber,
            salesReturn.Status,
            salesReturn.Version,
            "Return note — not a tax invoice. Credits are issued through Accounting.");
        AppendParties(builder, legalEntity, "Customer", salesReturn.CustomerId, customer);
        AppendFacts(
            builder,
            ("Sales order", order?.DocumentNumber ?? salesReturn.SalesOrderId.ToString()),
            ("Delivery", delivery?.DocumentNumber ?? salesReturn.DeliveryRequestId.ToString()),
            ("Reason", salesReturn.Reason),
            ("Authorized at", Timestamp(salesReturn.AuthorizedAt)),
            ("Cancelled at", Timestamp(salesReturn.CancelledAt)),
            ("Cancellation reason", salesReturn.CancellationReason),
            ("Stock posting", salesReturn.StockPostingNumber),
            ("Stock status", salesReturn.StockStatus),
            ("Disposition reference", salesReturn.DispositionReference),
            ("Credit note", salesReturn.CreditNoteId?.ToString()),
            ("Accounting reference", salesReturn.AccountingReference));
        builder.AppendLine("<h2>Return lines</h2>");
        builder.AppendLine("<table>");
        builder.AppendLine("<thead><tr><th>#</th><th>Item code</th><th>Item name</th><th>UOM</th><th class=\"num\">Ordered</th><th class=\"num\">Delivered</th><th class=\"num\">Returned</th><th class=\"num\">Unit price</th><th class=\"num\">Discount</th><th class=\"num\">Line amount</th></tr></thead>");
        builder.AppendLine("<tbody>");
        foreach (var line in lines.OrderBy(x => x.LineNumber))
        {
            var ordered = orderLines.TryGetValue(line.SalesOrderLineId, out var orderLine)
                ? Quantity(orderLine.OrderedQuantity, line.Uom)
                : "—";
            var delivered = deliveryLines.TryGetValue(line.DeliveryRequestLineId, out var deliveryLine)
                ? Quantity(deliveryLine.DeliveredQuantity, line.Uom)
                : orderLines.TryGetValue(line.SalesOrderLineId, out var fallbackOrderLine)
                    ? Quantity(fallbackOrderLine.DeliveredQuantity, line.Uom)
                    : "—";
            builder.AppendLine("<tr>");
            builder.Append("<td class=\"num\">").Append(line.LineNumber.ToString(CultureInfo.InvariantCulture)).AppendLine("</td>");
            AppendItemCells(builder, line.ItemId, items);
            builder.Append("<td>").Append(Encode(line.Uom)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(ordered)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(delivered)).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Quantity(line.Quantity, line.Uom))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.UnitPrice, line.Currency))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Discount(line.DiscountPercent))).AppendLine("</td>");
            builder.Append("<td class=\"num\">").Append(Encode(Money(line.LineAmount, line.Currency))).AppendLine("</td>");
            builder.AppendLine("</tr>");
        }
        builder.AppendLine("</tbody>");
        builder.AppendLine("</table>");
        if (lines.Count > 0)
        {
            AppendTotal(builder, "Return value", Amounts.RoundMoney(lines.Sum(x => x.LineAmount)), lines[0].Currency);
        }
        AppendSignatures(builder, "Returned by", "Received by");
        End(builder);
        return builder.ToString();
    }

    private static void Begin(StringBuilder builder, string title)
    {
        builder.AppendLine("<!DOCTYPE html>");
        builder.AppendLine("<html lang=\"en\">");
        builder.AppendLine("<head>");
        builder.AppendLine("<meta charset=\"utf-8\">");
        builder.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        builder.Append("<title>").Append(Encode(title)).AppendLine("</title>");
        builder.AppendLine("""
            <style>
              :root { color-scheme: light; }
              * { box-sizing: border-box; }
              body { margin: 0; color: #17212b; background: #f5f7f8; font: 13px/1.45 "Segoe UI", Arial, sans-serif; }
              main { width: min(1100px, calc(100% - 32px)); margin: 28px auto; padding: 36px; background: #fff; border: 1px solid #d7dfe5; }
              header { display: flex; justify-content: space-between; gap: 24px; border-bottom: 2px solid #17212b; padding-bottom: 16px; }
              h1 { margin: 4px 0 0; font-size: 24px; line-height: 1.2; }
              h2 { margin: 22px 0 8px; font-size: 14px; }
              p { margin: 0; }
              .eyebrow { color: #5c6b78; font-size: 11px; font-weight: 700; letter-spacing: .08em; text-transform: uppercase; }
              .status { align-self: flex-start; border: 1px solid #9aa8b4; padding: 4px 10px; border-radius: 4px; font-size: 12px; font-weight: 700; text-transform: uppercase; white-space: nowrap; }
              .parties { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 18px; margin-top: 20px; }
              .card { border: 1px solid #d7dfe5; padding: 12px 14px; }
              .card h3 { margin: 0 0 6px; color: #5c6b78; font-size: 11px; letter-spacing: .05em; text-transform: uppercase; }
              .party-name { font-weight: 700; }
              .sub { color: #5c6b78; font-size: 11px; }
              .facts { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px 20px; margin-top: 16px; }
              .fact span { display: block; color: #5c6b78; font-size: 10px; font-weight: 700; letter-spacing: .05em; text-transform: uppercase; }
              .fact strong { display: block; margin-top: 2px; font-size: 12px; overflow-wrap: anywhere; }
              .mono { font-family: "SFMono-Regular", Consolas, "Liberation Mono", monospace; }
              table { width: 100%; border-collapse: collapse; font-size: 11px; }
              th, td { border: 1px solid #d7dfe5; padding: 6px 7px; text-align: left; vertical-align: top; overflow-wrap: anywhere; }
              th { background: #f0f4f6; color: #42505c; font-size: 10px; text-transform: uppercase; letter-spacing: .04em; }
              .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
              .notice { margin-top: 14px; padding: 9px 12px; border: 1px solid #d7dfe5; background: #f7f9fa; font-size: 11px; }
              .instructions { margin-top: 8px; white-space: pre-wrap; overflow-wrap: anywhere; }
              .totals { margin-top: 14px; display: flex; justify-content: flex-end; }
              .totals dl { min-width: 260px; margin: 0; border: 1px solid #d7dfe5; }
              .totals div { display: flex; justify-content: space-between; gap: 16px; padding: 7px 10px; border-top: 1px solid #d7dfe5; }
              .totals div:first-child { border-top: 0; }
              .totals dt { color: #5c6b78; }
              .totals dd { margin: 0; font-weight: 700; font-variant-numeric: tabular-nums; }
              .signatures { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 28px; margin-top: 34px; }
              .signature { border-top: 1px solid #17212b; padding-top: 6px; color: #5c6b78; font-size: 11px; }
              .signature strong { display: block; margin-bottom: 22px; color: #17212b; }
              footer { margin-top: 24px; color: #5c6b78; font-size: 10px; }
              @media (max-width: 720px) { main { padding: 20px; margin: 16px auto; } .parties, .facts, .signatures { grid-template-columns: 1fr; } header { display: block; } .status { display: inline-block; margin-top: 10px; } }
              @media print { body { background: #fff; } main { width: auto; margin: 0; border: 0; padding: 0; } }
              @page { margin: 12mm; }
            </style>
            """);
        builder.AppendLine("</head>");
        builder.AppendLine("<body>");
        builder.AppendLine("<main>");
    }

    private static void End(StringBuilder builder)
    {
        builder.AppendLine("<footer>Generated from the current sales record. No external resources are required to print this document.</footer>");
        builder.AppendLine("</main>");
        builder.AppendLine("</body>");
        builder.AppendLine("</html>");
    }

    private static void AppendHeader(
        StringBuilder builder,
        string label,
        string number,
        string status,
        int version,
        string notice)
    {
        builder.AppendLine("<header>");
        builder.AppendLine("<div>");
        builder.Append("<p class=\"eyebrow\">").Append(Encode(label)).AppendLine("</p>");
        builder.Append("<h1>").Append(Encode(number)).AppendLine("</h1>");
        builder.AppendLine("</div>");
        builder.Append("<div class=\"status\">").Append(Encode(status)).Append(" · v").Append(version.ToString(CultureInfo.InvariantCulture)).AppendLine("</div>");
        builder.AppendLine("</header>");
        builder.Append("<p class=\"notice\">").Append(Encode(notice)).AppendLine("</p>");
    }

    private static void AppendParties(
        StringBuilder builder,
        LegalEntitySnapshot entity,
        string partyLabel,
        Guid partyId,
        BusinessPartnerSnapshot? party)
    {
        builder.AppendLine("<section class=\"parties\">");
        builder.AppendLine("<div class=\"card\">");
        builder.AppendLine("<h3>Legal entity</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(EntityName(entity))).AppendLine("</p>");
        if (!string.IsNullOrWhiteSpace(entity.RegisteredAddress))
        {
            builder.Append("<p class=\"instructions\">").Append(Encode(entity.RegisteredAddress)).AppendLine("</p>");
        }
        builder.Append("<p class=\"sub\">Tax registration: ").Append(Encode(OrDash(entity.TaxRegistrationNumber))).AppendLine("</p>");
        builder.Append("<p class=\"sub\">VAT registered: ").Append(entity.IsVatRegistered ? "Yes" : "No").AppendLine("</p>");
        builder.AppendLine("</div>");
        builder.AppendLine("<div class=\"card\">");
        builder.Append("<h3>").Append(Encode(partyLabel)).AppendLine("</h3>");
        builder.Append("<p class=\"party-name\">").Append(Encode(PartyName(party, partyId))).AppendLine("</p>");
        if (party is not null)
        {
            builder.Append("<p class=\"sub\">Partner code: ").Append(Encode(OrDash(party.Code))).AppendLine("</p>");
        }
        builder.AppendLine("</div>");
        builder.AppendLine("</section>");
    }

    private static void AppendFacts(StringBuilder builder, params (string Label, string? Value)[] facts)
    {
        builder.AppendLine("<section class=\"facts\">");
        foreach (var (label, value) in facts)
        {
            builder.AppendLine("<div class=\"fact\">");
            builder.Append("<span>").Append(Encode(label)).AppendLine("</span>");
            builder.Append("<strong>").Append(Encode(OrDash(value))).AppendLine("</strong>");
            builder.AppendLine("</div>");
        }
        builder.AppendLine("</section>");
    }

    private static void AppendItemCells(StringBuilder builder, Guid itemId, IReadOnlyDictionary<Guid, ItemSnapshot> items)
    {
        builder.Append("<td class=\"mono\">").Append(Encode(ItemCode(itemId, items))).AppendLine("</td>");
        builder.Append("<td>").Append(Encode(ItemName(itemId, items))).AppendLine("</td>");
    }

    private static void AppendTotal(StringBuilder builder, string label, decimal amount, string currency)
    {
        builder.AppendLine("<section class=\"totals\">");
        builder.AppendLine("<dl>");
        builder.Append("<div><dt>").Append(Encode(label)).Append("</dt><dd>").Append(Encode(Money(amount, currency))).AppendLine("</dd></div>");
        builder.AppendLine("</dl>");
        builder.AppendLine("</section>");
    }

    private static void AppendSignatures(StringBuilder builder, string left, string right)
    {
        builder.AppendLine("<section class=\"signatures\">");
        builder.Append("<div class=\"signature\"><strong>").Append(Encode(left)).AppendLine("</strong>Name / signature / date</div>");
        builder.Append("<div class=\"signature\"><strong>").Append(Encode(right)).AppendLine("</strong>Name / signature / date</div>");
        builder.AppendLine("</section>");
    }

    private static string EntityName(LegalEntitySnapshot entity) =>
        string.IsNullOrWhiteSpace(entity.LegalEntityName) ? entity.LegalEntityId.ToString() : entity.LegalEntityName;

    private static string PartyName(BusinessPartnerSnapshot? party, Guid partyId) =>
        party is null ? partyId.ToString() : $"{party.Code} · {party.Name}";

    private static string ItemCode(Guid itemId, IReadOnlyDictionary<Guid, ItemSnapshot> items) =>
        items.TryGetValue(itemId, out var item) ? item.Code : itemId.ToString();

    private static string ItemName(Guid itemId, IReadOnlyDictionary<Guid, ItemSnapshot> items) =>
        items.TryGetValue(itemId, out var item) ? item.Name : "";

    private static string OrderShipTo(SalesOrder order) =>
        JoinParts(
            order.ShipToName,
            order.ShipToLine1,
            order.ShipToLine2,
            order.ShipToCity,
            order.ShipToPostalCode,
            order.ShipToCountryCode,
            order.ShipToContactName,
            order.ShipToContactEmail,
            order.ShipToContactPhone);

    private static string DeliveryShipTo(DeliveryRequest delivery, SalesOrder? order) =>
        JoinParts(
            delivery.ShipToName,
            delivery.ShipToLine1,
            delivery.ShipToLine2,
            delivery.ShipToCity,
            delivery.ShipToPostalCode,
            delivery.ShipToCountryCode,
            delivery.ShipToContactName,
            delivery.ShipToContactEmail,
            delivery.ShipToContactPhone) is { Length: > 0 } value
            ? value
            : order is null ? "" : OrderShipTo(order);

    private static string JoinParts(params string?[] values) =>
        string.Join(" · ", values.Where(value => !string.IsNullOrWhiteSpace(value)));

    private static string Quantity(decimal amount, string uom) =>
        $"{Format.QuantityValue(amount)} {uom}";

    private static string Money(decimal amount, string currency) =>
        $"{Format.MoneyValue(amount)} {currency}";

    private static string Discount(decimal percent) =>
        percent == 0m
            ? "—"
            : $"{percent.ToString("0.####", CultureInfo.InvariantCulture)}%";

    private static string Date(DateOnly? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";

    private static string Timestamp(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) ?? "—";

    private static string OrDash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;

    private static string Encode(string? value) =>
        WebUtility.HtmlEncode(value ?? "");
}
