using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

internal static partial class SalesReturnsEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILotContextReader lotContexts,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? salesOrderId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(SalesPermissions.Read, entityId, cancellationToken);
        }
        else
        {
            session.Demand(SalesPermissions.Read);
        }

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.SalesReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateEntityIds = await query
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntityIds = await scopeAuthorizer.AllowedLegalEntityIds(
                SalesPermissions.Read,
                candidateEntityIds,
                cancellationToken);
            query = query.Where(x => allowedEntityIds.Contains(x.LegalEntityId));
        }

        if (salesOrderId is { } orderId)
        {
            query = query.Where(x => x.SalesOrderId == orderId);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (normalized is not (SalesReturnStatuses.Draft or SalesReturnStatuses.Authorized or SalesReturnStatuses.Cancelled))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a sales return status.",
                    new Dictionary<string, string> { ["status"] = "draft, authorized, or cancelled." });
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
            : await database.SalesReturnLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.SalesReturnId))
                .ToListAsync(cancellationToken);

        var byReturn = lineRows.GroupBy(x => x.SalesReturnId).ToDictionary(x => x.Key, x => x.ToList());
        var views = await SalesReturnQueries.ViewsWithContextsAsync(
            rows,
            byReturn,
            lotContexts,
            cancellationToken);

        return Results.Ok(new PageView<SalesReturnView>(
            views,
            Paging.Meta(rows, hasMore, x => x.Id)));
    }

    internal static async Task<IResult> Get(
        Guid salesReturnId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILotContextReader lotContexts,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var salesReturn = await SalesReturnQueries.FindAsync(
            database,
            tenantId,
            salesReturnId,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No sales return matches the identifier.");

        await scopeAuthorizer.Demand(SalesPermissions.Read, salesReturn.LegalEntityId, cancellationToken);

        var view = await SalesReturnQueries.ViewAsync(
            database,
            tenantId,
            salesReturnId,
            lotContexts,
            cancellationToken);
        context.SetVersionHeader(salesReturn.Version);
        return Results.Ok(view);
    }

    internal static async Task<IResult> Create(
        CreateSalesReturnRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IWarehouseDirectory warehouses,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.SalesOrderId == Guid.Empty || body.DeliveryRequestId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.SALES_RETURN_DELIVERY_REQUIRED,
                "A sales return requires an original delivery.",
                new Dictionary<string, string> { ["deliveryRequestId"] = "Required." });
        }

        var reason = Format.Text(body.Reason, "reason", 500, true);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A sales return requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, body.SalesOrderId, cancellationToken);
        var orderLines = await SalesOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var delivery = await DeliveryRequestQueries.LockAsync(
            database,
            tenantId,
            body.DeliveryRequestId,
            cancellationToken);

        var demandedWarehouses = new HashSet<Guid> { delivery.WarehouseId };
        await scopeAuthorizer.DemandWarehouse(SalesPermissions.ReturnManage, delivery.WarehouseId, cancellationToken);

        if (delivery.SalesOrderId != order.Id)
        {
            throw new Rejection(
                RejectionCodes.SALES_RETURN_DELIVERY_REQUIRED,
                "The delivery request does not belong to the sales order.",
                new Dictionary<string, string> { ["deliveryRequestId"] = delivery.Id.ToString() });
        }

        if (!DeliveryRequestStatuses.IsIssued(delivery.Status))
        {
            throw new Rejection(
                RejectionCodes.SALES_RETURN_DELIVERY_REQUIRED,
                "A sales return requires a confirmed delivery.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var deliveryLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            delivery.Id,
            cancellationToken);

        var deliveryLineById = deliveryLines.ToDictionary(x => x.Id);
        var deliveryLineIds = deliveryLines.Select(x => x.Id).ToList();
        var itemSnapshots = (await items.GetMany(
                tenantId,
                deliveryLines.Select(x => x.ItemId).Distinct().ToArray(),
                cancellationToken))
            .ToDictionary(x => x.ItemId);
        var returnLineRows = await (
                from line in database.SalesReturnLines.AsNoTracking()
                join header in database.SalesReturns.AsNoTracking() on line.SalesReturnId equals header.Id
                where line.TenantId == tenantId
                    && header.TenantId == tenantId
                    && deliveryLineIds.Contains(line.DeliveryRequestLineId)
                    && (header.Status == SalesReturnStatuses.Authorized || header.Status == SalesReturnStatuses.Draft)
                select new { line.DeliveryRequestLineId, line.Quantity, header.Status })
            .ToListAsync(cancellationToken);
        var authorizedByDeliveryLine = returnLineRows
            .Where(x => x.Status == SalesReturnStatuses.Authorized)
            .GroupBy(x => x.DeliveryRequestLineId)
            .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => x.Quantity)));
        var draftByDeliveryLine = returnLineRows
            .Where(x => x.Status == SalesReturnStatuses.Draft)
            .GroupBy(x => x.DeliveryRequestLineId)
            .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => x.Quantity)));
        var requestedByDeliveryLine = new Dictionary<Guid, decimal>();
        var salesReturnId = Guid.NewGuid();
        var prepared = new List<SalesReturnLine>(body.Lines.Count);

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var payload = body.Lines[index];
            var field = $"lines[{index}]";

            if (!orderLineById.TryGetValue(payload.SalesOrderLineId, out var orderLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The sales order line does not belong to this sales order.",
                    new Dictionary<string, string> { [$"{field}.salesOrderLineId"] = payload.SalesOrderLineId.ToString() });
            }

            var deliveryLine = payload.DeliveryRequestLineId is { } deliveryLineId
                ? deliveryLineById.GetValueOrDefault(deliveryLineId)
                : deliveryLines.FirstOrDefault(x => x.SalesOrderLineId == orderLine.Id);

            if (deliveryLine is null || deliveryLine.SalesOrderLineId != orderLine.Id)
            {
                throw new Rejection(
                    RejectionCodes.SALES_RETURN_DELIVERY_REQUIRED,
                    "The return line must reference a line of the original delivery for the sales order line.",
                    new Dictionary<string, string> { [$"{field}.deliveryRequestLineId"] = "Required." });
            }

            if (payload.ItemId != Guid.Empty && payload.ItemId != deliveryLine.ItemId)
            {
                throw new Rejection(
                    RejectionCodes.SALES_RETURN_ITEM_MISMATCH,
                    "The return line item does not match the delivered item.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = deliveryLine.ItemId.ToString() });
            }

            var quantity = SalesFormat.ParseQuantity(payload.Quantity, orderLine.Uom, $"{field}.quantity");
            var lotId = payload.LotId ?? deliveryLine.LotId;
            var serialId = payload.SerialId ?? deliveryLine.SerialId;

            if (payload.LotId is not null && deliveryLine.LotId is not null && payload.LotId != deliveryLine.LotId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_MISMATCH,
                    "The return lot does not match the delivered lot.",
                    new Dictionary<string, string> { [$"{field}.lotId"] = "Must match the delivered lot." });
            }

            if (payload.SerialId is not null && deliveryLine.SerialId is not null && payload.SerialId != deliveryLine.SerialId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_MISMATCH,
                    "The return serial number does not match the delivered serial number.",
                    new Dictionary<string, string> { [$"{field}.serialId"] = "Must match the delivered serial number." });
            }

            if (!itemSnapshots.TryGetValue(deliveryLine.ItemId, out var itemSnapshot))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No item matches the identifier.");
            }

            SalesItems.EnsureTracking(
                itemSnapshot,
                quantity.Value,
                lotId,
                serialId,
                field);

            var requested = Amounts.RoundQuantity(
                requestedByDeliveryLine.GetValueOrDefault(deliveryLine.Id) + quantity.Value);
            var returnable = Amounts.RoundQuantity(
                deliveryLine.DeliveredQuantity
                - authorizedByDeliveryLine.GetValueOrDefault(deliveryLine.Id)
                - draftByDeliveryLine.GetValueOrDefault(deliveryLine.Id));

            if (requested > returnable)
            {
                throw new Rejection(
                    RejectionCodes.SALES_RETURN_EXCEEDS_DELIVERED,
                    "The return quantity exceeds the delivered quantity minus the quantity already returned or reserved by draft returns.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity.value"] = returnable.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["deliveryRequestLineId"] = deliveryLine.Id.ToString(),
                        ["salesOrderLineId"] = orderLine.Id.ToString()
                    });
            }

            requestedByDeliveryLine[deliveryLine.Id] = requested;
            var storageLocationId = payload.StorageLocationId ?? orderLine.StorageLocationId ?? deliveryLine.StorageLocationId;
            await SalesOrderLineValidation.ValidateWarehouseAsync(
                warehouses,
                tenantId,
                order.LegalEntityId,
                orderLine.WarehouseId,
                storageLocationId,
                field,
                cancellationToken);

            if (demandedWarehouses.Add(orderLine.WarehouseId))
            {
                await scopeAuthorizer.DemandWarehouse(SalesPermissions.ReturnManage, orderLine.WarehouseId, cancellationToken);
            }

            prepared.Add(new SalesReturnLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                SalesReturnId = salesReturnId,
                LineNumber = index + 1,
                SalesOrderLineId = orderLine.Id,
                DeliveryRequestLineId = deliveryLine.Id,
                ItemId = deliveryLine.ItemId,
                WarehouseId = orderLine.WarehouseId,
                StorageLocationId = storageLocationId,
                LotId = lotId,
                SerialId = serialId,
                Uom = quantity.Uom,
                Quantity = quantity.Value,
                UnitPrice = orderLine.UnitPrice,
                DiscountPercent = orderLine.DiscountPercent,
                Currency = orderLine.Currency,
                LineAmount = SalesFormat.LineAmount(quantity.Value, orderLine.UnitPrice, orderLine.DiscountPercent)
            });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "sales_return", order.LegalEntityId),
            cancellationToken);

        var salesReturn = new SalesReturn
        {
            Id = salesReturnId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            SalesOrderId = order.Id,
            DeliveryRequestId = delivery.Id,
            CustomerId = order.CustomerId,
            LegalEntityId = order.LegalEntityId,
            Status = SalesReturnStatuses.Draft,
            Reason = reason,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now
        };

        database.SalesReturns.Add(salesReturn);
        database.SalesReturnLines.AddRange(prepared);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "SalesReturnCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesReturnId,
                    salesReturn.DocumentNumber,
                    salesOrderId = order.Id,
                    deliveryRequestId = delivery.Id,
                    salesReturn.LegalEntityId,
                    salesReturn.CustomerId,
                    reason,
                    lines = prepared.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.DeliveryRequestLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.LotId,
                        x.SerialId
                    })
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "SalesReturn",
                salesReturn.Id,
                salesReturn.LegalEntityId,
                null,
                new { salesReturn.DocumentNumber, salesReturn.DeliveryRequestId, lineCount = prepared.Count }),
            cancellationToken);

        context.SetVersionHeader(salesReturn.Version);
        return Results.Created(
            $"/api/v1/sales-returns/{salesReturn.Id}",
            SalesReturnQueries.View(salesReturn, prepared));
    }

    internal static async Task<IResult> Authorize(
        Guid salesReturnId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings movements,
        ICustomerReturnCrediting customerReturnCrediting,
        ILotContextReader lotContexts,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var salesReturn = await SalesReturnQueries.LockAsync(database, tenantId, salesReturnId, cancellationToken);
        var lines = await SalesReturnQueries.LockLinesAsync(
            database,
            tenantId,
            salesReturnId,
            cancellationToken);
        await DemandReturnWarehousesAsync(
            scopeAuthorizer,
            lines.Select(x => x.WarehouseId),
            salesReturn.LegalEntityId,
            cancellationToken);

        if (salesReturn.Status == SalesReturnStatuses.Authorized)
        {
            await transaction.RollbackAsync(cancellationToken);

            context.SetVersionHeader(salesReturn.Version);
            return Results.Ok(await SalesReturnQueries.ViewWithContextsAsync(
                salesReturn,
                lines,
                lotContexts,
                cancellationToken));
        }

        request.RequireVersion(salesReturn.Version);

        if (salesReturn.Status != SalesReturnStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.SALES_RETURN_TRANSITION_INVALID,
                $"A sales return in {salesReturn.Status} cannot be authorized.",
                new Dictionary<string, string> { ["status"] = salesReturn.Status });
        }

        var orderLines = await SalesOrderQueries.LockLinesAsync(
            database,
            tenantId,
            salesReturn.SalesOrderId,
            cancellationToken);

        var orderLineById = orderLines.ToDictionary(x => x.Id);
        var deliveryLines = await DeliveryRequestQueries.LinesAsync(
            database,
            tenantId,
            salesReturn.DeliveryRequestId,
            cancellationToken);
        var deliveryLineById = deliveryLines.ToDictionary(x => x.Id);
        var deliveryLineIds = deliveryLines.Select(x => x.Id).ToList();
        var previouslyReturned = await (
                from returnLine in database.SalesReturnLines.AsNoTracking()
                join existingReturn in database.SalesReturns.AsNoTracking() on returnLine.SalesReturnId equals existingReturn.Id
                where returnLine.TenantId == tenantId
                    && existingReturn.TenantId == tenantId
                    && existingReturn.Status == SalesReturnStatuses.Authorized
                    && deliveryLineIds.Contains(returnLine.DeliveryRequestLineId)
                select new { returnLine.DeliveryRequestLineId, returnLine.Quantity })
            .ToListAsync(cancellationToken);
        var returnedByDeliveryLine = previouslyReturned
            .GroupBy(x => x.DeliveryRequestLineId)
            .ToDictionary(group => group.Key, group => Amounts.RoundQuantity(group.Sum(x => x.Quantity)));
        var requestedByDeliveryLine = lines
            .GroupBy(x => x.DeliveryRequestLineId)
            .ToDictionary(x => x.Key, x => Amounts.RoundQuantity(x.Sum(y => y.Quantity)));
        var requestedByOrderLine = lines
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(x => x.Key, x => Amounts.RoundQuantity(x.Sum(y => y.Quantity)));

        foreach (var line in lines)
        {
            if (!deliveryLineById.TryGetValue(line.DeliveryRequestLineId, out var deliveryLine)
                || deliveryLine.SalesOrderLineId != line.SalesOrderLineId)
            {
                throw new Rejection(
                    RejectionCodes.SALES_RETURN_ITEM_MISMATCH,
                    "The return line does not match the original delivery line.",
                    new Dictionary<string, string> { ["deliveryRequestLineId"] = line.DeliveryRequestLineId.ToString() });
            }
        }

        foreach (var (deliveryLineId, requested) in requestedByDeliveryLine)
        {
            var deliveryLine = deliveryLineById[deliveryLineId];

            if (!orderLineById.ContainsKey(deliveryLine.SalesOrderLineId))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "The sales order line does not belong to the sales order.",
                    new Dictionary<string, string> { ["salesOrderLineId"] = deliveryLine.SalesOrderLineId.ToString() });
            }

            var returnable = Amounts.RoundQuantity(
                deliveryLine.DeliveredQuantity - returnedByDeliveryLine.GetValueOrDefault(deliveryLineId));

            if (requested > returnable)
            {
                throw new Rejection(
                    RejectionCodes.SALES_RETURN_EXCEEDS_DELIVERED,
                    "The return quantity exceeds the delivered quantity minus the quantity already returned.",
                    new Dictionary<string, string>
                    {
                        ["deliveryRequestLineId"] = deliveryLineId.ToString(),
                        ["salesOrderLineId"] = deliveryLine.SalesOrderLineId.ToString(),
                        ["returnable"] = returnable.ToString("0.000000", CultureInfo.InvariantCulture),
                        ["requested"] = requested.ToString("0.000000", CultureInfo.InvariantCulture)
                    });
            }
        }

        var movement = await movements.PostSalesReturnReceipt(
            new StockMovementRequest(
                $"sales-return:{salesReturn.Id}",
                salesReturn.LegalEntityId,
                new DocumentReference("Sales", "sales_return", salesReturn.Id)
                {
                    DocumentNumber = salesReturn.DocumentNumber,
                    Version = salesReturn.Version
                },
                lines
                    .Select(line =>
                    {
                        var deliveryLotId = deliveryLineById.TryGetValue(line.DeliveryRequestLineId, out var deliveryLine)
                            ? deliveryLine.LotId
                            : null;
                        var lotConsumptions = deliveryLotId is { } originalLotId && line.LotId is not null
                            ? new[] { new LotConsumption(originalLotId, line.Quantity, line.Uom) }
                            : null;

                        return new StockMovementLine(
                            ItemId: line.ItemId,
                            Quantity: line.Quantity,
                            Uom: line.Uom,
                            WarehouseId: line.WarehouseId,
                            StorageLocationId: line.StorageLocationId,
                            LotId: line.LotId,
                            SerialId: line.SerialId,
                            LotConsumptions: lotConsumptions);
                    })
                    .ToList()),
            cancellationToken);

        if (movement.Lines.Count != lines.Count)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH,
                "The Inventory return receipt result did not report one line per return line.",
                new Dictionary<string, string>
                {
                    ["expectedLines"] = lines.Count.ToString(),
                    ["returnedLines"] = movement.Lines.Count.ToString()
                });
        }

        var movementByLine = movement.Lines.ToDictionary(x => x.LineIndex);

        for (var index = 0; index < lines.Count; index++)
        {
            if (!movementByLine.TryGetValue(index, out var movementLine))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LEDGER_PROJECTION_MISMATCH,
                    "The Inventory return receipt result omitted a return line.",
                    new Dictionary<string, string> { ["lineIndex"] = index.ToString() });
            }

            var line = lines[index];
            var updatedLine = line with
            {
                StockStatus = movementLine.StockStatus,
                DispositionReference = movementLine.DispositionReference
            };

            database.Entry(line).CurrentValues.SetValues(updatedLine);
            lines[index] = updatedLine;
        }

        var credit = await customerReturnCrediting.CreditReturn(
            new CustomerReturnCreditRequest(
                $"sales-return-credit:{salesReturn.Id}",
                tenantId,
                session.UserId,
                salesReturn.LegalEntityId,
                salesReturn.CustomerId,
                salesReturn.DeliveryRequestId,
                salesReturn.Id,
                salesReturn.DocumentNumber,
                lines.Select(x => new CustomerReturnCreditLine(x.ItemId, x.Quantity, x.Uom)).ToList(),
                lines.Count > 0 ? lines[0].Currency : "",
                DateOnly.FromDateTime(now.UtcDateTime),
                salesReturn.Reason,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)),
            cancellationToken);

        foreach (var (orderLineId, requested) in requestedByOrderLine)
        {
            var line = orderLineById[orderLineId];
            var updatedLine = line with
            {
                ReturnedQuantity = Amounts.RoundQuantity(line.ReturnedQuantity + requested)
            };

            database.Entry(line).CurrentValues.SetValues(updatedLine);
        }

        var stockStatuses = lines
            .Select(x => x.StockStatus)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .ToList();
        var returnStockStatus = stockStatuses.Count switch
        {
            0 => "",
            1 => stockStatuses[0],
            _ => stockStatuses.Contains(StockStatuses.QualityHold)
                ? StockStatuses.QualityHold
                : stockStatuses[0]
        };
        var dispositionReferences = lines
            .Select(x => x.DispositionReference)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .ToList();
        var dispositionReference = dispositionReferences.Count switch
        {
            0 => null,
            1 => dispositionReferences[0],
            _ => lines
                .FirstOrDefault(x => x.StockStatus == StockStatuses.QualityHold
                    && !string.IsNullOrWhiteSpace(x.DispositionReference))
                ?.DispositionReference ?? dispositionReferences[0]
        };

        var updated = salesReturn with
        {
            Version = salesReturn.Version + 1,
            Status = SalesReturnStatuses.Authorized,
            AuthorizedAt = now,
            StockPostingId = movement.PostingId,
            StockPostingNumber = movement.DocumentNumber,
            StockStatus = returnStockStatus,
            DispositionReference = dispositionReference,
            CreditNoteId = credit.CreditNoteId,
            AccountingReference = credit.DocumentNumber,
            UpdatedAt = now
        };

        database.Entry(salesReturn).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "SalesReturnAuthorized",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesReturnId = salesReturn.Id,
                    salesReturn.DocumentNumber,
                    salesReturn.SalesOrderId,
                    salesReturn.DeliveryRequestId,
                    salesReturn.LegalEntityId,
                    salesReturn.CustomerId,
                    authorizedAt = now,
                    stockPostingId = movement.PostingId,
                    stockPostingNumber = movement.DocumentNumber,
                    stockStatus = returnStockStatus,
                    dispositionReference,
                    creditNoteId = credit.CreditNoteId,
                    accountingReference = credit.DocumentNumber,
                    lines = lines.Select(x => new
                    {
                        x.SalesOrderLineId,
                        x.DeliveryRequestLineId,
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.LotId,
                        x.SerialId,
                        x.StockStatus,
                        x.DispositionReference
                    })
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "authorized",
                "SalesReturn",
                salesReturn.Id,
                salesReturn.LegalEntityId,
                new { status = salesReturn.Status, salesReturn.Version },
                new
                {
                    status = updated.Status,
                    updated.Version,
                    stockPostingId = movement.PostingId,
                    stockStatus = updated.StockStatus,
                    dispositionReference = updated.DispositionReference,
                    creditNoteId = credit.CreditNoteId,
                    accountingReference = credit.DocumentNumber,
                    authorizedAt = now
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await SalesReturnQueries.ViewWithContextsAsync(
            updated,
            lines,
            lotContexts,
            cancellationToken));
    }

    private static async Task DemandReturnWarehousesAsync(
        IScopeAuthorizer scopeAuthorizer,
        IEnumerable<Guid> warehouseIds,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var distinct = warehouseIds.Distinct().ToList();

        if (distinct.Count == 0)
        {
            await scopeAuthorizer.Demand(SalesPermissions.ReturnManage, legalEntityId, cancellationToken);
            return;
        }

        foreach (var warehouseId in distinct)
        {
            await scopeAuthorizer.DemandWarehouse(SalesPermissions.ReturnManage, warehouseId, cancellationToken);
        }
    }
}
