using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Sales;

internal sealed class GoodsIssueInboxWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<GoodsIssueInboxWorker> logger) : BackgroundService
{
    private const int BatchSize = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Goods issue inbox sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
        }
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var feeds = scope.ServiceProvider.GetServices<IOutboxFeed>()
            .Where(feed => string.Equals(feed.Module, "Inventory", StringComparison.Ordinal))
            .ToArray();
        var database = scope.ServiceProvider.GetRequiredService<SalesDbContext>();

        await AdvisoryLocks.TryRunExclusiveAsync(
            database.Database,
            "worker:sales:goods_issue_inbox",
            token => SweepFeedsAsync(feeds, database, token),
            cancellationToken);
    }

    private async Task SweepFeedsAsync(
        IReadOnlyList<IOutboxFeed> feeds,
        SalesDbContext database,
        CancellationToken cancellationToken)
    {
        foreach (var feed in feeds)
        {
            var cursor = await database.SalesInboxMessages
                .AsNoTracking()
                .Where(x => x.Module == "Inventory")
                .OrderByDescending(x => x.OccurredAt)
                .ThenByDescending(x => x.EventId)
                .Select(x => new { x.OccurredAt, x.EventId })
                .FirstOrDefaultAsync(cancellationToken);
            var occurredAfter = cursor?.OccurredAt is { } occurredAt && occurredAt > DateTimeOffset.MinValue.AddMinutes(2)
                ? occurredAt.AddMinutes(-2)
                : DateTimeOffset.MinValue;
            var events = await feed.ReadAfterAsync(
                occurredAfter,
                Guid.Empty,
                BatchSize,
                cancellationToken);

            foreach (var item in events) await ProcessAsync(item, cancellationToken);
        }
    }

    private async Task ProcessAsync(OutboxEvent item, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        var alreadyRecorded = await database.SalesInboxMessages
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == item.TenantId && x.Module == item.Module && x.EventId == item.Id,
                cancellationToken);

        if (alreadyRecorded) return;

        CustomerInvoicePreparation? invoicePreparation = null;
        ConfirmedDeliveryEvent? confirmedEvent = null;
        DeliveryRequest? lockedDelivery = null;

        try
        {
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            database.SalesInboxMessages.Add(new SalesInboxMessage
            {
                Id = Guid.NewGuid(),
                TenantId = item.TenantId,
                Module = item.Module,
                EventId = item.Id,
                Type = item.Type,
                OccurredAt = item.OccurredAt,
                ProcessedAt = DateTimeOffset.UtcNow
            });

            if (item.Type == "GoodsIssuePosted")
                (invoicePreparation, confirmedEvent, lockedDelivery) = await ProjectAsync(
                    scope.ServiceProvider,
                    database,
                    item,
                    cancellationToken);

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Rejection rejection)
        {
            logger.LogWarning(
                rejection,
                "Inventory event {EventId} could not be projected: {Code}",
                item.Id,
                rejection.Code);
            database.ChangeTracker.Clear();
            database.SalesInboxMessages.Add(new SalesInboxMessage
            {
                Id = Guid.NewGuid(),
                TenantId = item.TenantId,
                Module = item.Module,
                EventId = item.Id,
                Type = item.Type,
                OccurredAt = item.OccurredAt,
                ProcessedAt = DateTimeOffset.UtcNow,
                FailureCode = rejection.Code.Length <= 128 ? rejection.Code : rejection.Code[..128]
            });

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
            }

            return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Inventory event {EventId} could not be read.", item.Id);
            database.ChangeTracker.Clear();
            database.SalesInboxMessages.Add(new SalesInboxMessage
            {
                Id = Guid.NewGuid(),
                TenantId = item.TenantId,
                Module = item.Module,
                EventId = item.Id,
                Type = item.Type,
                OccurredAt = item.OccurredAt,
                ProcessedAt = DateTimeOffset.UtcNow,
                FailureCode = exception.GetType().Name
            });

            try
            {
                await database.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
            }

            return;
        }

        if (invoicePreparation is null || confirmedEvent is null || lockedDelivery is null) return;

        var invoicing = scope.ServiceProvider.GetRequiredService<ICustomerInvoicing>();
        var legalEntities = scope.ServiceProvider.GetRequiredService<ILegalEntityDirectory>();
        var attemptEntity = await legalEntities.Get(lockedDelivery.LegalEntityId, cancellationToken);
        var attemptBusinessDate = Format.BusinessDate(attemptEntity.TimeZone, DateTimeOffset.UtcNow);
        var attempt = await CustomerInvoiceWorkflow.AttemptAsync(
            invoicing,
            invoicePreparation.Request,
            attemptBusinessDate,
            invoicePreparation.Lines,
            lockedDelivery,
            invoicePreparation.FailureCode,
            cancellationToken);
        var outcome = await CustomerInvoiceWorkflow.ApplyAsync(
            database,
            item.TenantId,
            invoicePreparation.Request.Id,
            attempt,
            invoicePreparation.Lines,
            false,
            false,
            item.CorrelationId,
            cancellationToken,
            confirmedEvent);

        var auditTrail = scope.ServiceProvider.GetRequiredService<IAuditTrail>();
        await auditTrail.Append(
            new AuditEntry(
                "confirmed",
                "DeliveryRequest",
                lockedDelivery.Id,
                lockedDelivery.LegalEntityId,
                new { status = lockedDelivery.Status, lockedDelivery.Version },
                new
                {
                    status = DeliveryRequestStatuses.Confirmed,
                    version = lockedDelivery.Version + 1,
                    stockPostingId = confirmedEvent.StockPostingId,
                    invoiceId = outcome.Request.InvoiceId,
                    orderStatus = outcome.OrderStatus
                }),
            cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                outcome.Posted ? "requested" : "failed",
                "CustomerInvoiceRequest",
                invoicePreparation.Request.Id,
                invoicePreparation.Request.LegalEntityId,
                null,
                new
                {
                    outcome.Request.InvoiceNumber,
                    outcome.Request.TotalAmount,
                    outcome.Request.Status,
                    outcome.Request.FailureCode,
                    deliveryRequestId = lockedDelivery.Id
                }),
            cancellationToken);
    }

    private static async
        Task<(CustomerInvoicePreparation? InvoicePreparation, ConfirmedDeliveryEvent? ConfirmedEvent, DeliveryRequest?
            LockedDelivery)> ProjectAsync(
            IServiceProvider services,
            SalesDbContext database,
            OutboxEvent item,
            CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(item.Payload);
        var root = document.RootElement;

        if (!root.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object
                                                           || !source.TryGetProperty("module", out var moduleElement)
                                                           || !string.Equals(moduleElement.GetString(), "Sales",
                                                               StringComparison.Ordinal)
                                                           || !source.TryGetProperty("documentType",
                                                               out var documentTypeElement)
                                                           || !source.TryGetProperty("documentId",
                                                               out var documentIdElement)
                                                           || documentIdElement.ValueKind != JsonValueKind.String
                                                           || !Guid.TryParse(documentIdElement.GetString(),
                                                               out var documentId))
            return (null, null, null);

        var tenantId = item.TenantId;
        var documentType = documentTypeElement.GetString() ?? "";
        var eventLines =
            new List<(Guid ItemId, Guid WarehouseId, Guid? StorageLocationId, Guid? LotId, Guid? SerialId, decimal
                Quantity)>();

        if (!root.TryGetProperty("lines", out var linesElement) || linesElement.ValueKind != JsonValueKind.Array)
            return (null, null, null);

        foreach (var line in linesElement.EnumerateArray())
        {
            if (!GuidElement(line, "itemId", out var lineItemId)
                || !GuidElement(line, "warehouseId", out var lineWarehouseId)
                || !line.TryGetProperty("quantity", out var quantityElement)
                || quantityElement.ValueKind != JsonValueKind.Number)
                continue;

            eventLines.Add((
                lineItemId,
                lineWarehouseId,
                GuidOrNull(line, "storageLocationId"),
                GuidOrNull(line, "lotId"),
                GuidOrNull(line, "serialId"),
                Math.Abs(quantityElement.GetDecimal())));
        }

        if (documentType is "delivery")
        {
            if (!GuidElement(root, "postingId", out var postingId)) return (null, null, null);

            var postingNumber = root.TryGetProperty("documentNumber", out var documentNumberElement)
                ? documentNumberElement.GetString() ?? ""
                : "";
            return await ProjectDeliveryAsync(services, database, tenantId, documentId, postingId, postingNumber,
                item.OccurredAt, eventLines, cancellationToken);
        }

        if (documentType is "sales_order")
            await ProjectSalesOrderAsync(services, database, tenantId, documentId, eventLines, cancellationToken);

        return (null, null, null);
    }

    private static async
        Task<(CustomerInvoicePreparation? InvoicePreparation, ConfirmedDeliveryEvent? ConfirmedEvent, DeliveryRequest?
            LockedDelivery)> ProjectDeliveryAsync(
            IServiceProvider services,
            SalesDbContext database,
            Guid tenantId,
            Guid deliveryRequestId,
            Guid postingId,
            string postingNumber,
            DateTimeOffset goodsIssueAt,
            List<(Guid ItemId, Guid WarehouseId, Guid? StorageLocationId, Guid? LotId, Guid? SerialId, decimal Quantity
                )> eventLines,
            CancellationToken cancellationToken)
    {
        var delivery = await DeliveryRequestQueries.LockAsync(database, tenantId, deliveryRequestId, cancellationToken);

        if (delivery.StockPostingId == postingId) return (null, null, null);

        if (delivery.Status != DeliveryRequestStatuses.Open)
            throw new Rejection(
                RejectionCodes.SALES_DELIVERY_TRANSITION_INVALID,
                $"A delivery request in {delivery.Status} cannot be confirmed from an inventory event.");

        var deliveryLines =
            await DeliveryRequestQueries.LockLinesAsync(database, tenantId, deliveryRequestId, cancellationToken);
        var order = await SalesOrderQueries.LockAsync(database, tenantId, delivery.SalesOrderId, cancellationToken);

        if (order.Status is not (SalesOrderStatuses.PartiallyReserved
            or SalesOrderStatuses.Reserved
            or SalesOrderStatuses.PartiallyDelivered
            or SalesOrderStatuses.PartiallyInvoiced))
            throw new Rejection(
                RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
                $"A sales order in {order.Status} cannot deliver.");

        var orderLines = await SalesOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var remainingByKey = eventLines
            .GroupBy(x => (x.ItemId, x.WarehouseId, x.StorageLocationId, x.LotId, x.SerialId))
            .ToDictionary(x => x.Key, x => Amounts.RoundQuantity(x.Sum(y => y.Quantity)));
        var deliveredByOrderLine = new Dictionary<Guid, decimal>();
        var matched = 0m;

        for (var index = 0; index < deliveryLines.Count; index++)
        {
            var line = deliveryLines[index];
            var key = (line.ItemId, delivery.WarehouseId, StorageLocationId: (Guid?)line.StorageLocationId, line.LotId,
                line.SerialId);

            if (!remainingByKey.TryGetValue(key, out var available) || available <= 0) continue;

            var take = Math.Min(available, Amounts.RoundQuantity(line.RequestedQuantity - line.DeliveredQuantity));

            if (take <= 0) continue;

            remainingByKey[key] = Amounts.RoundQuantity(available - take);
            matched = Amounts.RoundQuantity(matched + take);
            var updatedLine = line with { DeliveredQuantity = Amounts.RoundQuantity(line.DeliveredQuantity + take) };
            database.Entry(line).CurrentValues.SetValues(updatedLine);
            deliveryLines[index] = updatedLine;
            deliveredByOrderLine[line.SalesOrderLineId] = Amounts.RoundQuantity(
                deliveredByOrderLine.GetValueOrDefault(line.SalesOrderLineId) + take);
        }

        if (matched <= 0)
            throw new Rejection(
                RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH,
                "No goods issue line matches a delivery request line.");

        var reservations = services.GetRequiredService<IStockReservations>();
        var items = services.GetRequiredService<IItemCatalog>();
        var creditSettings = services.GetRequiredService<ICustomerCreditSettings>();
        var legalEntities = services.GetRequiredService<ILegalEntityDirectory>();
        var (invoicePreparation, confirmedEvent) = await DeliveryPosting.FinalizeConfirmedDeliveryAsync(
            database,
            reservations,
            items,
            creditSettings,
            legalEntities,
            tenantId,
            delivery.CreatedBy,
            DateTimeOffset.UtcNow,
            goodsIssueAt,
            order,
            delivery,
            deliveryLines,
            orderLines,
            deliveredByOrderLine,
            postingId,
            postingNumber,
            cancellationToken);

        return (invoicePreparation, confirmedEvent, delivery);
    }

    private static async Task ProjectSalesOrderAsync(
        IServiceProvider services,
        SalesDbContext database,
        Guid tenantId,
        Guid salesOrderId,
        List<(Guid ItemId, Guid WarehouseId, Guid? StorageLocationId, Guid? LotId, Guid? SerialId, decimal Quantity)>
            eventLines,
        CancellationToken cancellationToken)
    {
        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);
        var orderLines = await SalesOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var reservations = services.GetRequiredService<IStockReservations>();
        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            orderLines,
            cancellationToken);
        var currentLines = projection.Lines.ToList();
        var remainingByItem = eventLines
            .GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => Amounts.RoundQuantity(x.Sum(y => y.Quantity)));
        var updatedLines = new List<SalesOrderLine>(currentLines.Count);

        foreach (var line in currentLines)
        {
            var remaining =
                Amounts.RoundQuantity(line.OrderedQuantity - line.DeliveredQuantity - line.CancelledQuantity);
            var take = 0m;

            if (remainingByItem.TryGetValue(line.ItemId, out var available) && available > 0)
            {
                take = Math.Min(available, remaining);
                remainingByItem[line.ItemId] = Amounts.RoundQuantity(available - take);
            }

            if (take <= 0)
            {
                updatedLines.Add(line);
                continue;
            }

            var deliveredQuantity = Amounts.RoundQuantity(line.DeliveredQuantity + take);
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
            updatedLines.Add(updatedLine);
        }

        var nextStatus = OrderLifecycle.AfterFulfillment(updatedLines, order.Status);

        if (nextStatus != order.Status) OrderLifecycle.EnsureTransition(order.Status, nextStatus);

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        database.Entry(order).CurrentValues.SetValues(updatedOrder);
    }

    private static Guid? GuidOrNull(JsonElement element, string property)
    {
        return GuidElement(element, property, out var value) ? value : null;
    }

    private static bool GuidElement(JsonElement element, string property, out Guid value)
    {
        value = Guid.Empty;

        return element.TryGetProperty(property, out var propertyValue)
               && propertyValue.ValueKind == JsonValueKind.String
               && Guid.TryParse(propertyValue.GetString(), out value);
    }
}