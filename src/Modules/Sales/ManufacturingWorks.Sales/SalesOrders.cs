using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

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
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No sales order matches the identifier.");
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
                "PLATFORM_SETTING_VALUE_INVALID",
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
        SalesFormat.Money(order.TotalAmount, order.Currency),
        order.CreditDecision is null
            ? null
            : new CreditCheckView(
                order.CreditExposure is { } exposure
                    ? SalesFormat.Money(exposure, order.Currency)
                    : null,
                order.CreditLimit is { } limit
                    ? SalesFormat.Money(limit, order.Currency)
                    : null,
                order.CreditDecision,
                order.CreditObservedAt),
        order.CreditOverrideActorId,
        order.CreditOverrideReason,
        order.CancellationReason,
        order.ConfirmedAt,
        order.CancelledAt,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new SalesOrderLineView(
                line.Id,
                line.LineNumber,
                line.ItemId,
                line.WarehouseId,
                line.StorageLocationId,
                line.LotId,
                line.Uom,
                line.RequiredDate,
                SalesFormat.Quantity(line.OrderedQuantity, line.Uom),
                SalesFormat.Quantity(line.ReservedQuantity, line.Uom),
                SalesFormat.Quantity(line.DeliveredQuantity, line.Uom),
                SalesFormat.Quantity(line.InvoicedQuantity, line.Uom),
                SalesFormat.Quantity(line.ReturnedQuantity, line.Uom),
                SalesFormat.Quantity(line.CancelledQuantity, line.Uom),
                SalesFormat.Quantity(line.BackorderQuantity, line.Uom),
                SalesFormat.Money(line.InvoicedAmount, line.Currency),
                SalesFormat.Money(line.UnitPrice, line.Currency),
                line.PriceSource,
                line.DiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.AppliedMaxDiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.Currency,
                SalesFormat.Money(line.LineAmount, line.Currency)))
            .ToList(),
        order.Version);

    internal static async Task<SalesOrderView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid salesOrderId,
        CancellationToken cancellationToken)
    {
        var order = await FindAsync(database, tenantId, salesOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No sales order matches the identifier.");

        var lines = await LinesAsync(database, tenantId, salesOrderId, cancellationToken);
        return View(order, lines);
    }
}

internal static class SalesOrdersEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = SalesRequest.Limit(request);
        var cursor = SalesRequest.Cursor(request);
        SalesOrderQueries.EnsureStatus(status);

        var query = database.SalesOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (customerId is { } customer)
        {
            query = query.Where(x => x.CustomerId == customer);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(x => x.Status == status.Trim());
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await SalesPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.SalesOrderLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.SalesOrderId))
                .ToListAsync(cancellationToken);

        var byOrder = lineRows.GroupBy(x => x.SalesOrderId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(row => SalesOrderQueries.View(row, byOrder.GetValueOrDefault(row.Id, [])))
            .ToList();

        return Results.Ok(new PageView<SalesOrderView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? SalesRequest.EncodeCursor(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateSalesOrderRequest body,
        SalesDbContext database,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty || body.CustomerId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A legal entity and a customer are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["customerId"] = "Required.",
                });
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A sales order requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("SALES_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        await SalesPartners.EnsureCustomerAsync(partners, body.CustomerId, cancellationToken);

        Quotation? quotation = null;
        List<QuotationLine> quotationLines = [];

        if (body.SourceQuotationId is { } quotationId)
        {
            quotation = await QuotationQueries.FindAsync(database, tenantId, quotationId, cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No quotation matches the identifier.");

            if (quotation.LegalEntityId != body.LegalEntityId || quotation.CustomerId != body.CustomerId)
            {
                throw new Rejection(
                    "SALES_QUOTATION_MISMATCH",
                    "The quotation belongs to another legal entity or customer.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotationId.ToString() });
            }

            if (quotation.Status != QuotationStatuses.Accepted)
            {
                throw new Rejection(
                    "SALES_QUOTATION_NOT_ACCEPTED",
                    "A sales order can cite only an accepted quotation.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotationId.ToString() });
            }

            quotationLines = await QuotationQueries.LinesAsync(database, tenantId, quotationId, cancellationToken);
        }

        var orderDate = SalesFormat.EnsureDate(body.OrderDate, "orderDate");
        var requestedDeliveryDate = SalesFormat.EnsureDate(body.RequestedDeliveryDate, "requestedDeliveryDate");
        var maxDiscount = SalesSettings.MaxDiscountPercent(configuration);
        var orderId = Guid.NewGuid();
        var lines = new List<SalesOrderLine>(body.Lines.Count);

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var payload = body.Lines[index];
            var field = $"lines[{index}]";

            if (payload.ItemId == Guid.Empty || payload.WarehouseId == Guid.Empty)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "Every line requires an item and a warehouse.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.itemId"] = "Required.",
                        [$"{field}.warehouseId"] = "Required.",
                    });
            }

            var quantity = SalesFormat.ParseQuantity(payload.Quantity, payload.Uom, $"{field}.quantity");
            var requiredDate = SalesFormat.EnsureDate(
                payload.RequiredDate ?? body.RequestedDeliveryDate,
                $"{field}.requiredDate");

            var quoted = quotationLines.FirstOrDefault(x => x.ItemId == payload.ItemId);
            var price = (Amount: 0m, Currency: "", Source: SalesSources.Manual);

            if (payload.UnitPrice is null && quoted is not null)
            {
                price = (quoted.UnitPrice, quoted.Currency, quoted.PriceSource);
            }
            else
            {
                var parsed = SalesFormat.ParsePrice(payload.UnitPrice, entity.BaseCurrency, $"{field}.unitPrice");
                price = (parsed.Amount, parsed.Currency, SalesSources.Manual);
            }

            var discountFromQuotation = payload.DiscountPercent is null && quoted is not null;
            var discount = discountFromQuotation
                ? quoted!.DiscountPercent
                : SalesFormat.ParseDiscount(payload.DiscountPercent, $"{field}.discountPercent");
            var appliedMaxDiscount = discountFromQuotation
                ? quoted!.AppliedMaxDiscountPercent
                : maxDiscount;

            var overrideActorId = (Guid?)null;
            var overrideReason = (string?)null;

            if (discount > appliedMaxDiscount)
            {
                if (discountFromQuotation && quoted!.DiscountOverrideActorId is { } quotationOverrideActor)
                {
                    overrideActorId = quotationOverrideActor;
                    overrideReason = quoted.DiscountOverrideReason;
                }
                else
                {
                    if (!session.Holds(SalesPermissions.OrderApprove))
                    {
                        throw new Rejection(
                            "SALES_DISCOUNT_OVERRIDE_REQUIRED",
                            $"The discount exceeds the configured maximum of {appliedMaxDiscount:0.0000} percent.",
                            new Dictionary<string, string> { [$"{field}.discountPercent"] = "Requires sales.order.approve." });
                    }

                    overrideReason = SalesFormat.Text(
                        payload.DiscountOverrideReason,
                        $"{field}.discountOverrideReason",
                        500,
                        true);
                    overrideActorId = session.UserId;
                }
            }

            lines.Add(new SalesOrderLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                SalesOrderId = orderId,
                LineNumber = index + 1,
                ItemId = payload.ItemId,
                WarehouseId = payload.WarehouseId,
                StorageLocationId = payload.StorageLocationId,
                LotId = payload.LotId,
                Uom = quantity.Uom,
                RequiredDate = requiredDate,
                OrderedQuantity = quantity.Value,
                ReservedQuantity = 0,
                DeliveredQuantity = 0,
                InvoicedQuantity = 0,
                ReturnedQuantity = 0,
                CancelledQuantity = 0,
                BackorderQuantity = quantity.Value,
                UnitPrice = price.Amount,
                PriceSource = price.Source,
                DiscountPercent = discount,
                AppliedMaxDiscountPercent = appliedMaxDiscount,
                DiscountOverrideActorId = overrideActorId,
                DiscountOverrideReason = overrideReason,
                Currency = price.Currency,
                LineAmount = SalesFormat.LineAmount(quantity.Value, price.Amount, discount),
                InvoicedAmount = 0,
            });
        }

        var total = SalesFormat.RoundMoney(lines.Sum(x => x.LineAmount));

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "sales_order", body.LegalEntityId),
            cancellationToken);

        var order = new SalesOrder
        {
            Id = orderId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = body.LegalEntityId,
            CustomerId = body.CustomerId,
            SourceQuotationId = body.SourceQuotationId,
            Status = SalesOrderStatuses.Draft,
            OrderDate = orderDate,
            RequestedDeliveryDate = requestedDeliveryDate,
            Currency = entity.BaseCurrency,
            TotalAmount = total,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.SalesOrders.Add(order);
        database.SalesOrderLines.AddRange(lines);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SalesOrderCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesOrderId = orderId,
                    order.DocumentNumber,
                    order.LegalEntityId,
                    order.CustomerId,
                    order.SourceQuotationId,
                    order.OrderDate,
                    order.RequestedDeliveryDate,
                    order.Currency,
                    order.TotalAmount,
                    lines = lines.Select(x => new
                    {
                        x.ItemId,
                        x.WarehouseId,
                        quantity = x.OrderedQuantity,
                        x.Uom,
                        x.UnitPrice,
                        x.DiscountPercent,
                        x.RequiredDate,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
            new AuditEntry(
                "created",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                null,
                new { order.DocumentNumber, order.CustomerId, order.TotalAmount, lineCount = lines.Count }),
            cancellationToken);

        SalesRequest.SetVersionHeader(context, order.Version);
        return Results.Created(
            $"/api/v1/sales-orders/{order.Id}",
            SalesOrderQueries.View(order, lines));
    }

    internal static async Task<IResult> Get(
        Guid salesOrderId,
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.Read);
        var order = await SalesOrderQueries.FindAsync(
            database,
            session.RequiredTenantId,
            salesOrderId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No sales order matches the identifier.");

        var lines = await SalesOrderQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            salesOrderId,
            cancellationToken);

        SalesRequest.SetVersionHeader(context, order.Version);
        return Results.Ok(SalesOrderQueries.View(order, lines));
    }
}
