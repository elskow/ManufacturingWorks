using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using Microsoft.EntityFrameworkCore;
using ContractCustomerInvoiceRequest = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest;

namespace ManufacturingWorks.Sales;

internal sealed record CustomerInvoicePreparation(
    CustomerInvoiceRequest Request,
    IReadOnlyList<CustomerInvoiceRequestLine> Lines,
    string? FailureCode);

internal sealed record CustomerInvoiceAttemptOutcome(
    CustomerInvoiceResult? Invoice,
    string? FailureCode);

internal sealed record CustomerInvoiceApplyOutcome(
    CustomerInvoiceRequest Request,
    bool Applied,
    bool Posted,
    string OrderStatus);

internal sealed record ConfirmedDeliveryEvent(
    Guid DeliveryRequestId,
    string DeliveryNumber,
    Guid SalesOrderId,
    string OrderNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid WarehouseId,
    DateOnly ShipDate,
    Guid StockPostingId,
    string StockPostingNumber,
    DateTimeOffset ConfirmedAt,
    DateTimeOffset GoodsIssueAt,
    DateOnly GoodsIssueDate,
    IReadOnlyList<DeliveryRequestLine> Lines);

internal static class CustomerInvoiceWorkflow
{
    internal static async Task<CustomerInvoicePreparation> PrepareAsync(
        IItemCatalog items,
        ICustomerCreditSettings creditSettings,
        Guid tenantId,
        Guid userId,
        DateTimeOffset now,
        DateOnly invoiceDate,
        DateOnly businessDate,
        SalesOrder order,
        DeliveryRequest delivery,
        IReadOnlyList<DeliveryRequestLine> deliveryLines,
        CustomerInvoiceRequest? existing,
        string? requestIdempotencyKey,
        CancellationToken cancellationToken)
    {
        var activeLines = deliveryLines
            .Where(x => x.DeliveredQuantity > 0)
            .ToList();

        if (activeLines.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A customer invoice request requires a delivered quantity.",
                new Dictionary<string, string> { ["deliveryRequestId"] = delivery.Id.ToString() });
        }

        var itemIds = activeLines.Select(x => x.ItemId).Distinct().ToArray();
        var settingsByItem = new Dictionary<Guid, ItemCompanySettings>();
        string? failureCode = null;

        try
        {
            settingsByItem = (await items.GetCompanySettingsMany(tenantId, itemIds, delivery.LegalEntityId, cancellationToken))
                .ToDictionary(x => x.ItemId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Rejection rejection)
        {
            failureCode = rejection.Code;
        }
        catch (Exception)
        {
            failureCode = RejectionCodes.SALES_INVOICE_UNAVAILABLE;
        }

        var taxCodes = new Dictionary<Guid, string>();
        var missingTaxCode = false;

        foreach (var itemId in itemIds)
        {
            if (!settingsByItem.TryGetValue(itemId, out var settings))
            {
                missingTaxCode = true;
                continue;
            }

            var taxCode = string.IsNullOrWhiteSpace(settings.SalesTaxCode)
                ? settings.DefaultTaxCode
                : settings.SalesTaxCode;

            if (string.IsNullOrWhiteSpace(taxCode))
            {
                missingTaxCode = true;
                continue;
            }

            taxCodes[itemId] = taxCode.Trim();
        }

        CustomerCreditSettings? customerSettings = null;

        try
        {
            customerSettings = await creditSettings.Get(
                tenantId,
                order.CustomerId,
                delivery.LegalEntityId,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Rejection rejection)
        {
            failureCode ??= rejection.Code;
        }
        catch (Exception)
        {
            failureCode ??= RejectionCodes.SALES_INVOICE_UNAVAILABLE;
        }
        var paymentTermsCode = string.IsNullOrWhiteSpace(customerSettings?.PaymentTermCode)
            ? null
            : customerSettings.PaymentTermCode.Trim();
        var taxRegistration = string.IsNullOrWhiteSpace(customerSettings?.TaxRegistration)
            ? null
            : customerSettings.TaxRegistration.Trim();
        var requestId = existing?.Id ?? Guid.NewGuid();
        var idempotencyKey = !string.IsNullOrWhiteSpace(existing?.IdempotencyKey)
            ? existing.IdempotencyKey
            : !string.IsNullOrWhiteSpace(requestIdempotencyKey)
                ? requestIdempotencyKey!
                : $"sales:CustomerInvoiceRequest:{delivery.Id}:{delivery.Version}";
        var lines = activeLines
            .Select((line, index) => new CustomerInvoiceRequestLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                CustomerInvoiceRequestId = requestId,
                LineNumber = index + 1,
                SalesOrderLineId = line.SalesOrderLineId,
                ItemId = line.ItemId,
                Quantity = Amounts.RoundQuantity(line.DeliveredQuantity),
                Uom = line.Uom,
                UnitPrice = Amounts.RoundMoney(SalesFormat.NetUnitPrice(line.UnitPrice, line.DiscountPercent)),
                LineAmount = SalesFormat.LineAmount(line.DeliveredQuantity, line.UnitPrice, line.DiscountPercent),
                TaxCode = taxCodes.GetValueOrDefault(line.ItemId),
                Description = null
            })
            .ToList();
        var netAmount = Amounts.RoundMoney(lines.Sum(x => x.LineAmount));
        var request = new CustomerInvoiceRequest
        {
            Id = requestId,
            TenantId = tenantId,
            SalesOrderId = order.Id,
            DeliveryRequestId = delivery.Id,
            CustomerId = order.CustomerId,
            LegalEntityId = delivery.LegalEntityId,
            Currency = order.Currency,
            PaymentTermsCode = paymentTermsCode,
            TaxRegistration = taxRegistration,
            IdempotencyKey = idempotencyKey,
            InvoiceDate = invoiceDate,
            NetAmount = netAmount,
            TaxAmount = 0m,
            TotalAmount = netAmount,
            Status = CustomerInvoiceRequestStatuses.Requested,
            RequestedAt = existing?.RequestedAt ?? now,
            FailureCode = null,
            InvoiceId = null,
            InvoiceNumber = null,
            CreatedBy = existing?.CreatedBy ?? userId
        };

        var futureDateFailure = invoiceDate > businessDate ? SalesRejections.InvoiceDateFuture : null;
        return new CustomerInvoicePreparation(
            request,
            lines,
            failureCode ?? futureDateFailure ?? (missingTaxCode ? RejectionCodes.SALES_TAX_CODE_MISSING : null));
    }

    internal static async Task PersistRequestedAsync(
        SalesDbContext database,
        CustomerInvoicePreparation preparation,
        bool replaceExisting,
        CancellationToken cancellationToken)
    {
        var request = preparation.Request;

        if (replaceExisting)
        {
            await database.CustomerInvoiceRequestLines
                .Where(x => x.TenantId == request.TenantId && x.CustomerInvoiceRequestId == request.Id)
                .ExecuteDeleteAsync(cancellationToken);
            var tracked = database.CustomerInvoiceRequests.Local.FirstOrDefault(x => x.Id == request.Id);

            if (tracked is not null)
            {
                database.Entry(tracked).CurrentValues.SetValues(request);
            }
            else
            {
                database.CustomerInvoiceRequests.Update(request);
            }
        }
        else
        {
            database.CustomerInvoiceRequests.Add(request);
        }

        database.CustomerInvoiceRequestLines.AddRange(preparation.Lines);
    }

    internal static async Task<CustomerInvoiceAttemptOutcome> AttemptAsync(
        ICustomerInvoicing invoicing,
        CustomerInvoiceRequest request,
        DateOnly businessDate,
        IReadOnlyList<CustomerInvoiceRequestLine> lines,
        DeliveryRequest delivery,
        string? preparationFailureCode,
        CancellationToken cancellationToken)
    {
        if (request.InvoiceDate > businessDate)
        {
            return new CustomerInvoiceAttemptOutcome(null, SalesRejections.InvoiceDateFuture);
        }

        if (!string.IsNullOrWhiteSpace(preparationFailureCode))
        {
            return new CustomerInvoiceAttemptOutcome(null, preparationFailureCode);
        }

        try
        {
            var invoice = await invoicing.RequestInvoice(
                new ContractCustomerInvoiceRequest(
                    IdempotencyKey: request.IdempotencyKey,
                    TenantId: request.TenantId,
                    ActorUserId: request.CreatedBy,
                    LegalEntityId: request.LegalEntityId,
                    CustomerId: request.CustomerId,
                    DeliveryId: delivery.Id,
                    DeliveryNumber: delivery.DocumentNumber,
                    InvoiceDate: request.InvoiceDate,
                    Currency: request.Currency,
                    PaymentTermsCode: request.PaymentTermsCode,
                    Lines: lines
                        .Select(line => new CustomerInvoiceLine(
                            line.ItemId,
                            line.Quantity,
                            line.Uom,
                            line.UnitPrice,
                            line.TaxCode,
                            line.Description))
                        .ToList(),
                    TaxRegistration: request.TaxRegistration),
                cancellationToken);

            return new CustomerInvoiceAttemptOutcome(invoice, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Rejection rejection)
        {
            return new CustomerInvoiceAttemptOutcome(null, rejection.Code);
        }
        catch (Exception)
        {
            return new CustomerInvoiceAttemptOutcome(null, RejectionCodes.SALES_INVOICE_UNAVAILABLE);
        }
    }

    internal static async Task<CustomerInvoiceApplyOutcome> ApplyAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid invoiceRequestId,
        CustomerInvoiceAttemptOutcome attempt,
        IReadOnlyList<CustomerInvoiceRequestLine> requestLines,
        bool bumpOrderVersion,
        bool bumpDeliveryVersion,
        string? correlationId,
        CancellationToken cancellationToken,
        ConfirmedDeliveryEvent? confirmedEvent = null)
    {
        database.ChangeTracker.Clear();
        var now = DateTimeOffset.UtcNow;
        var resolvedCorrelationId = correlationId ?? Guid.NewGuid().ToString("N");
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.customer_invoice_requests
            WHERE tenant_id = {tenantId} AND id = {invoiceRequestId}
            FOR UPDATE
            """,
            cancellationToken);

        var request = await database.CustomerInvoiceRequests
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == invoiceRequestId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No customer invoice request matches the identifier.");

        if (request.Status == CustomerInvoiceRequestStatuses.Posted)
        {
            AddDeliveryConfirmed(
                database,
                tenantId,
                confirmedEvent,
                request.InvoiceId,
                request.InvoiceNumber,
                request.InvoiceDate,
                resolvedCorrelationId);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            var currentOrderStatus = await database.SalesOrders
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == request.SalesOrderId)
                .Select(x => x.Status)
                .FirstOrDefaultAsync(cancellationToken) ?? SalesOrderStatuses.Confirmed;

            return new CustomerInvoiceApplyOutcome(request, false, true, currentOrderStatus);
        }

        var invoice = attempt.Invoice;

        if (invoice is null)
        {
            var failedRequest = request with
            {
                Status = CustomerInvoiceRequestStatuses.Failed,
                FailureCode = attempt.FailureCode ?? RejectionCodes.SALES_INVOICE_UNAVAILABLE,
                InvoiceId = null,
                InvoiceNumber = null
            };

            database.Entry(request).CurrentValues.SetValues(failedRequest);
            AddDeliveryConfirmed(database, tenantId, confirmedEvent, null, null, failedRequest.InvoiceDate, resolvedCorrelationId);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            var orderStatus = await database.SalesOrders
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == request.SalesOrderId)
                .Select(x => x.Status)
                .FirstOrDefaultAsync(cancellationToken) ?? SalesOrderStatuses.Confirmed;

            return new CustomerInvoiceApplyOutcome(failedRequest, true, false, orderStatus);
        }

        var delivery = await DeliveryRequestQueries.LockAsync(
            database,
            tenantId,
            request.DeliveryRequestId,
            cancellationToken);
        var order = await SalesOrderQueries.LockAsync(
            database,
            tenantId,
            request.SalesOrderId,
            cancellationToken);
        var orderLines = await SalesOrderQueries.LockLinesAsync(
            database,
            tenantId,
            order.Id,
            cancellationToken);
        var lineById = orderLines.ToDictionary(x => x.Id);
        var requestedGroups = requestLines
            .GroupBy(x => x.SalesOrderLineId)
            .Select(group => new
            {
                SalesOrderLineId = group.Key,
                Quantity = Amounts.RoundQuantity(group.Sum(x => x.Quantity)),
                RequestAmount = Amounts.RoundMoney(group.Sum(x => x.LineAmount))
            })
            .ToList();
        var requestedTotal = Amounts.RoundMoney(requestedGroups.Sum(x => x.RequestAmount));
        var allocatedAmounts = new Dictionary<Guid, decimal>(requestedGroups.Count);
        var invoiceAmount = Amounts.RoundMoney(invoice.NetAmount);
        var remaining = invoiceAmount;

        for (var index = 0; index < requestedGroups.Count; index++)
        {
            var group = requestedGroups[index];
            var share = index == requestedGroups.Count - 1
                ? remaining
                : requestedTotal == 0m
                    ? Amounts.RoundMoney(invoiceAmount / requestedGroups.Count)
                    : Amounts.RoundMoney(invoiceAmount * group.RequestAmount / requestedTotal);
            allocatedAmounts[group.SalesOrderLineId] = share;
            remaining = Amounts.RoundMoney(remaining - share);
        }

        foreach (var group in requestedGroups)
        {
            if (!lineById.TryGetValue(group.SalesOrderLineId, out var line))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The sales order line does not belong to this sales order.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = group.SalesOrderLineId.ToString() });
            }

            var updatedLine = line with
            {
                InvoicedQuantity = Amounts.RoundQuantity(line.InvoicedQuantity + group.Quantity),
                InvoicedAmount = Amounts.RoundMoney(line.InvoicedAmount + allocatedAmounts[group.SalesOrderLineId])
            };

            SalesReservations.UpdateLine(database, updatedLine);
            lineById[group.SalesOrderLineId] = updatedLine;
        }

        var updatedOrderLines = orderLines.Select(x => lineById[x.Id]).ToList();
        var nextStatus = OrderLifecycle.AfterFulfillment(updatedOrderLines, order.Status);

        if (nextStatus != order.Status)
        {
            OrderLifecycle.EnsureTransition(order.Status, nextStatus);
        }

        var updatedOrder = order with
        {
            Version = bumpOrderVersion ? order.Version + 1 : order.Version,
            Status = nextStatus,
            UpdatedAt = now
        };

        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        var updatedDelivery = delivery with
        {
            Version = bumpDeliveryVersion ? delivery.Version + 1 : delivery.Version,
            InvoiceId = invoice.InvoiceId,
            InvoiceNumber = invoice.Number,
            InvoiceDate = request.InvoiceDate,
            UpdatedAt = now
        };

        database.Entry(delivery).CurrentValues.SetValues(updatedDelivery);

        var updatedRequest = request with
        {
            Status = CustomerInvoiceRequestStatuses.Posted,
            FailureCode = null,
            InvoiceId = invoice.InvoiceId,
            InvoiceNumber = invoice.Number,
            Currency = invoice.Currency,
            NetAmount = Amounts.RoundMoney(invoice.NetAmount),
            TaxAmount = Amounts.RoundMoney(invoice.TaxAmount),
            TotalAmount = Amounts.RoundMoney(invoice.TotalAmount)
        };

        database.Entry(request).CurrentValues.SetValues(updatedRequest);

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "CustomerInvoiceRequested",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    invoiceRequestId = request.Id,
                    deliveryRequestId = delivery.Id,
                    deliveryNumber = delivery.DocumentNumber,
                    salesOrderId = order.Id,
                    orderNumber = order.DocumentNumber,
                    order.CustomerId,
                    delivery.LegalEntityId,
                    paymentTermsCode = request.PaymentTermsCode,
                    taxRegistration = request.TaxRegistration,
                    invoiceId = invoice.InvoiceId,
                    invoiceNumber = invoice.Number,
                    invoiceDate = request.InvoiceDate,
                    currency = invoice.Currency,
                    netAmount = invoice.NetAmount,
                    taxAmount = invoice.TaxAmount,
                    totalAmount = invoice.TotalAmount,
                    idempotencyKey = request.IdempotencyKey,
                    lines = requestLines.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.UnitPrice,
                        x.LineAmount
                    })
                },
                now,
                resolvedCorrelationId));
        AddDeliveryConfirmed(database, tenantId, confirmedEvent, invoice.InvoiceId, invoice.Number, request.InvoiceDate, resolvedCorrelationId);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new CustomerInvoiceApplyOutcome(updatedRequest, true, true, nextStatus);
    }

    private static void AddDeliveryConfirmed(
        SalesDbContext database,
        Guid tenantId,
        ConfirmedDeliveryEvent? confirmedEvent,
        Guid? invoiceId,
        string? invoiceNumber,
        DateOnly invoiceDate,
        string correlationId)
    {
        if (confirmedEvent is null)
        {
            return;
        }

        var eventId = Guid.NewGuid();
        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "DeliveryConfirmed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = confirmedEvent.ConfirmedAt,
                    deliveryRequestId = confirmedEvent.DeliveryRequestId,
                    deliveryNumber = confirmedEvent.DeliveryNumber,
                    salesOrderId = confirmedEvent.SalesOrderId,
                    orderNumber = confirmedEvent.OrderNumber,
                    legalEntityId = confirmedEvent.LegalEntityId,
                    customerId = confirmedEvent.CustomerId,
                    warehouseId = confirmedEvent.WarehouseId,
                    shipDate = confirmedEvent.ShipDate,
                    confirmedAt = confirmedEvent.ConfirmedAt,
                    goodsIssueAt = confirmedEvent.GoodsIssueAt,
                    goodsIssueDate = confirmedEvent.GoodsIssueDate,
                    stockPostingId = confirmedEvent.StockPostingId,
                    stockPostingNumber = confirmedEvent.StockPostingNumber,
                    invoiceId,
                    invoiceNumber,
                    invoiceDate,
                    lines = confirmedEvent.Lines.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.ItemId,
                        quantity = x.DeliveredQuantity,
                        requestedQuantity = x.RequestedQuantity,
                        x.Uom,
                        x.LotId,
                        x.SerialId,
                        x.StorageLocationId
                    })
                },
                confirmedEvent.ConfirmedAt,
                correlationId));
    }
}
