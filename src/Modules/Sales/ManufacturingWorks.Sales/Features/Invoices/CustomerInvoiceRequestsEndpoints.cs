using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class CustomerInvoiceRequestsEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? salesOrderId,
        Guid? deliveryRequestId,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.CustomerInvoiceRequests
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (salesOrderId is { } orderId)
        {
            query = query.Where(x => x.SalesOrderId == orderId);
        }

        if (deliveryRequestId is { } deliveryId)
        {
            query = query.Where(x => x.DeliveryRequestId == deliveryId);
        }

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (normalized is not (CustomerInvoiceRequestStatuses.Requested
                or CustomerInvoiceRequestStatuses.Posted
                or CustomerInvoiceRequestStatuses.Failed))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a customer invoice request status.",
                    new Dictionary<string, string> { ["status"] = "requested, posted, or failed." });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.CustomerInvoiceRequestLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.CustomerInvoiceRequestId))
                .ToListAsync(cancellationToken);

        var byRequest = lineRows.GroupBy(x => x.CustomerInvoiceRequestId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(row => CustomerInvoiceRequestQueries.View(row, byRequest.GetValueOrDefault(row.Id, [])))
            .ToList();

        return Results.Ok(new PageView<CustomerInvoiceRequestView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateCustomerInvoiceRequestRequest body,
        SalesDbContext database,
        IItemCatalog items,
        ICustomerInvoicing invoicing,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.DeliveryManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var idempotencyKey = request.IdempotencyKey();

        if (body.SalesOrderId == Guid.Empty || body.DeliveryRequestId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A sales order and a delivery request are required.",
                new Dictionary<string, string>
                {
                    ["salesOrderId"] = "Required.",
                    ["deliveryRequestId"] = "Required.",
                });
        }

        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.Operation == "customer_invoice_request"
                    && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                database,
                tenantId,
                replay.ResourceId,
                cancellationToken));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var delivery = await DeliveryRequestQueries.LockAsync(
            database,
            tenantId,
            body.DeliveryRequestId,
            cancellationToken);

        if (delivery.SalesOrderId != body.SalesOrderId)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_ORDER_MISMATCH,
                "The delivery request does not belong to the sales order.",
                new Dictionary<string, string> { ["supplierDeliveryId"] = delivery.Id.ToString() });
        }

        if (delivery.Status != DeliveryRequestStatuses.Confirmed)
        {
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_NOT_CONFIRMED,
                "A customer invoice is requested only for a confirmed delivery.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var existing = await database.CustomerInvoiceRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DeliveryRequestId == delivery.Id,
                cancellationToken);

        if (existing is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                database,
                tenantId,
                existing.Id,
                cancellationToken));
        }

        var order = await SalesOrderQueries.FindAsync(database, tenantId, delivery.SalesOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales order matches the identifier.");

        var deliveryLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            delivery.Id,
            cancellationToken);

        var taxCodes = new Dictionary<Guid, string>();

        foreach (var itemId in deliveryLines.Select(x => x.ItemId).Distinct())
        {
            var settings = await items.GetCompanySettings(itemId, delivery.LegalEntityId, cancellationToken);

            if (string.IsNullOrWhiteSpace(settings.DefaultTaxCode))
            {
                throw new Rejection(
                    RejectionCodes.SALES_TAX_CODE_MISSING,
                    "Every invoiced item requires a default tax code for the legal entity.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }

            taxCodes[itemId] = settings.DefaultTaxCode;
        }

        var invoice = await invoicing.RequestInvoice(
            new ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest(
                $"sales-invoice:{delivery.Id}",
                delivery.LegalEntityId,
                order.CustomerId,
                delivery.Id,
                delivery.DocumentNumber,
                delivery.ShipDate,
                order.Currency,
                null,
                deliveryLines
                    .Select(line => new CustomerInvoiceLine(
                        line.ItemId,
                        line.RequestedQuantity,
                        line.Uom,
                        SalesFormat.NetUnitPrice(line.UnitPrice, line.DiscountPercent),
                        taxCodes[line.ItemId],
                        null))
                    .ToList()),
            cancellationToken);

        var invoiceRequestId = Guid.NewGuid();

        var invoiceRequest = new CustomerInvoiceRequest
        {
            Id = invoiceRequestId,
            TenantId = tenantId,
            SalesOrderId = order.Id,
            DeliveryRequestId = delivery.Id,
            CustomerId = order.CustomerId,
            LegalEntityId = delivery.LegalEntityId,
            Currency = invoice.Currency,
            NetAmount = Amounts.RoundMoney(invoice.NetAmount),
            TaxAmount = Amounts.RoundMoney(invoice.TaxAmount),
            TotalAmount = Amounts.RoundMoney(invoice.TotalAmount),
            Status = CustomerInvoiceRequestStatuses.Posted,
            RequestedAt = now,
            InvoiceId = invoice.InvoiceId,
            InvoiceNumber = invoice.Number,
            CreatedBy = session.UserId,
        };

        var invoiceLines = deliveryLines
            .Select((line, index) => new CustomerInvoiceRequestLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                CustomerInvoiceRequestId = invoiceRequestId,
                LineNumber = index + 1,
                SalesOrderLineId = line.SalesOrderLineId,
                ItemId = line.ItemId,
                Quantity = line.RequestedQuantity,
                Uom = line.Uom,
                UnitPrice = Amounts.RoundMoney(SalesFormat.NetUnitPrice(line.UnitPrice, line.DiscountPercent)),
                LineAmount = line.LineAmount,
                TaxCode = taxCodes[line.ItemId],
                Description = null,
            })
            .ToList();

        database.CustomerInvoiceRequests.Add(invoiceRequest);
        database.CustomerInvoiceRequestLines.AddRange(invoiceLines);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = "customer_invoice_request",
            Key = idempotencyKey,
            ResourceId = invoiceRequestId,
            CreatedAt = now,
        });

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CustomerInvoiceRequested",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    invoiceRequestId,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    orderNumber = order.DocumentNumber,
                    order.CustomerId,
                    delivery.LegalEntityId,
                    invoiceId = invoice.InvoiceId,
                    invoiceNumber = invoice.Number,
                    currency = invoice.Currency,
                    netAmount = invoice.NetAmount,
                    taxAmount = invoice.TaxAmount,
                    totalAmount = invoice.TotalAmount,
                    idempotencyKey = $"sales-invoice:{delivery.Id}",
                    lines = invoiceLines.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.UnitPrice,
                        x.LineAmount,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var concurrent = await database.CustomerInvoiceRequests
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.DeliveryRequestId == delivery.Id,
                    cancellationToken);

            if (concurrent is null)
            {
                throw;
            }

            return Results.Ok(await CustomerInvoiceRequestQueries.ViewAsync(
                database,
                tenantId,
                concurrent.Id,
                cancellationToken));
        }

        await auditTrail.Append(
            new AuditEntry(
                "requested",
                "CustomerInvoiceRequest",
                invoiceRequest.Id,
                invoiceRequest.LegalEntityId,
                null,
                new { invoiceRequest.InvoiceNumber, invoiceRequest.TotalAmount, deliveryRequestId = delivery.Id }),
            cancellationToken);

        return Results.Created(
            $"/api/v1/customer-invoice-requests/{invoiceRequest.Id}",
            CustomerInvoiceRequestQueries.View(invoiceRequest, invoiceLines));
    }
}
