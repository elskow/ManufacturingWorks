using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseReturnsEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ITrackingDirectory tracking,
        IWarehouseDirectory warehouses,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IStockMovementPostings stockMovements,
        IPurchaseReturnCrediting purchaseReturnCrediting,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CreatePurchaseReturnRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);

        var quantity = ProcurementFormat.ParseQuantity(body.Quantity, "quantity");
        var reasonCode = Format.Text(body.ReasonCode, "reasonCode", 48, true);

        if (body.PurchaseOrderId == Guid.Empty || body.PurchaseOrderLineId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase order and a purchase order line are required.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderId"] = "Required.",
                    ["purchaseOrderLineId"] = "Required."
                });
        }

        if (body.WarehouseId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A warehouse is required.",
                new Dictionary<string, string> { ["warehouseId"] = "Required." });
        }

        if (body.StorageLocationId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A source storage location is required.",
                new Dictionary<string, string> { ["storageLocationId"] = "Required." });
        }

        await scopeAuthorizer.DemandWarehouse(ProcurementPermissions.ReturnManage, body.WarehouseId, cancellationToken);

        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = ProcurementRequest.RequestFingerprint(body);
        var replay = await ProcurementRequest.FindIdempotencyAsync(
            database,
            tenantId,
            "purchase_return",
            idempotencyKey,
            fingerprint,
            cancellationToken);

        if (replay is not null)
        {
            var existing = await PurchaseReturnQueries.FindAsync(database, tenantId, replay.ResourceId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase return matches the identifier.");

            if (existing.Status == PurchaseReturnStatuses.Draft)
            {
                var completedReplay = await CompleteCoreAsync(database, scopeAuthorizer, stockMovements, purchaseReturnCrediting, auditTrail, tenantId, session.UserId, correlationId, existing.Id, null, cancellationToken);
                context.SetVersionHeader(completedReplay.Version);
                return Results.Ok(completedReplay);
            }

            var replayView = await PurchaseReturnQueries.ViewAsync(database, tenantId, existing.Id, cancellationToken);
            context.SetVersionHeader(replayView.Version);
            return Results.Ok(replayView);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, body.PurchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);
        await ProcurementScope.EnsureWarehouseAsync(
            warehouses,
            tenantId,
            order.LegalEntityId,
            body.WarehouseId,
            body.StorageLocationId,
            cancellationToken);

        var orderLine = await database.PurchaseOrderLines
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.PurchaseOrderId == order.Id
                    && x.Id == body.PurchaseOrderLineId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "The purchase order line does not belong to this purchase order.",
                new Dictionary<string, string> { ["purchaseOrderLineId"] = body.PurchaseOrderLineId.ToString() });

        await items.GetCompanySettings(tenantId, orderLine.ItemId, order.LegalEntityId, cancellationToken);
        var item = await items.Get(tenantId, orderLine.ItemId, cancellationToken);
        var converter = uomConverter;

        var baseQuantity = await ProcurementItems.BaseQuantityAsync(
            converter,
            tenantId,
            item,
            quantity.Value,
            quantity.Uom,
            cancellationToken);
        var returnQuantity = await ProcurementItems.FromBaseAsync(
            converter,
            tenantId,
            item,
            baseQuantity,
            orderLine.Uom,
            cancellationToken);

        if (returnQuantity <= 0m)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                "The return quantity converts to a positive purchase order line quantity.",
                new Dictionary<string, string>
                {
                    ["quantity"] = returnQuantity.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["uom"] = orderLine.Uom
                });
        }

        var alreadyReturned = await (
                from line in database.PurchaseReturnLines
                join header in database.PurchaseReturns on line.PurchaseReturnId equals header.Id
                where line.TenantId == tenantId
                    && line.PurchaseOrderLineId == orderLine.Id
                    && header.TenantId == tenantId
                    && header.Status == PurchaseReturnStatuses.Completed
                select line.Quantity)
            .SumAsync(cancellationToken);

        var returnable = Amounts.RoundQuantity(orderLine.ReceivedQuantity - alreadyReturned);

        if (returnQuantity > returnable)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RETURN_EXCEEDS,
                "The return quantity exceeds the received quantity minus the quantity already returned.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderLineId"] = orderLine.Id.ToString(),
                    ["returnable"] = returnable.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = returnQuantity.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        Guid? lotId = body.LotId;

        if (lotId is null && item.Tracking.LotTracked)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_REQUIRED,
                "A lot-tracked item requires a lot on the purchase return.",
                new Dictionary<string, string> { ["lotId"] = "Required for a lot-tracked item." });
        }

        if (lotId is { } explicitLotId)
        {
            if (!item.Tracking.LotTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                    $"The item {item.Code} is not lot-tracked.",
                    new Dictionary<string, string> { ["lotId"] = "The item is not lot-tracked." });
            }

            var explicitLots = await tracking.FindLots([explicitLotId], cancellationToken);

            if (!explicitLots.TryGetValue(explicitLotId, out var lot))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_FOUND,
                    "No lot matches the identifier.",
                    new Dictionary<string, string> { ["lotId"] = explicitLotId.ToString() });
            }

            if (lot.ItemId != orderLine.ItemId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_ITEM_MISMATCH,
                    "The lot belongs to another item.",
                    new Dictionary<string, string> { ["lotId"] = explicitLotId.ToString() });
            }
        }

        var suppliedSerialIds = body.SerialIds ?? [];
        var serialIds = suppliedSerialIds.ToArray();

        if (serialIds.Length != serialIds.Distinct().Count())
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_DUPLICATE,
                "A serial number appears more than once on the return.",
                new Dictionary<string, string> { ["serialIds"] = "Duplicate serial number." });
        }

        if (item.Tracking.SerialTracked)
        {
            if (serialIds.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_REQUIRED,
                    "A serial-tracked item requires serial numbers on the purchase return.",
                    new Dictionary<string, string> { ["serialIds"] = "Required for a serial-tracked item." });
            }

            if (returnQuantity != serialIds.Length)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_RETURN_SERIAL_COUNT,
                    "A serial-tracked return requires one serial number per returned unit.",
                    new Dictionary<string, string>
                    {
                        ["serialIds"] = $"Expected {returnQuantity:0} serial numbers."
                    });
            }

            var serialReferences = await tracking.FindSerials(serialIds, cancellationToken);

            foreach (var serialId in serialIds)
            {
                if (!serialReferences.TryGetValue(serialId, out var serial))
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_NOT_FOUND,
                        "No serial number matches the identifier.",
                        new Dictionary<string, string> { ["serialIds"] = serialId.ToString() });
                }

                if (serial.ItemId != orderLine.ItemId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_ITEM_MISMATCH,
                        "A serial number belongs to another item.",
                        new Dictionary<string, string> { ["serialIds"] = serialId.ToString() });
                }

                if (lotId is { } expectedLotId
                    && serial.LotId is { } serialLotId
                    && serialLotId != expectedLotId)
                {
                    throw new Rejection(
                        RejectionCodes.INVENTORY_SERIAL_LOT_MISMATCH,
                        "A serial number belongs to another lot.",
                        new Dictionary<string, string> { ["serialIds"] = serialId.ToString() });
                }
            }
        }
        else if (serialIds.Length > 0)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                $"The item {item.Code} is not serial-tracked.",
                new Dictionary<string, string> { ["serialIds"] = "The item is not serial-tracked." });
        }

        var postedReceiptLines = await (
                from receiptLine in database.GoodsReceiptLines.AsNoTracking()
                join receipt in database.GoodsReceipts.AsNoTracking() on receiptLine.GoodsReceiptId equals receipt.Id
                where receiptLine.TenantId == tenantId
                    && receipt.TenantId == tenantId
                    && receipt.Status == GoodsReceiptStatuses.Posted
                    && receipt.PurchaseOrderId == order.Id
                    && receiptLine.PurchaseOrderLineId == orderLine.Id
                select receiptLine)
            .ToListAsync(cancellationToken);

        if (postedReceiptLines.Count == 0)
        {
            throw new Rejection(
                ProcurementRejections.ReceiptNotPosted,
                "No posted goods receipt exists for the purchase order line.",
                new Dictionary<string, string> { ["purchaseOrderLineId"] = orderLine.Id.ToString() });
        }

        var matchingReceiptLines = postedReceiptLines;

        if (lotId is { } returnLotId)
        {
            matchingReceiptLines = matchingReceiptLines.Where(x => x.LotId == returnLotId).ToList();

            if (matchingReceiptLines.Count == 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_MISMATCH,
                    "The lot was not received on a posted goods receipt for this purchase order line.",
                    new Dictionary<string, string> { ["lotId"] = returnLotId.ToString() });
            }
        }

        if (serialIds.Length > 0)
        {
            var returnedSerials = serialIds.ToHashSet();
            var receivedSerials = postedReceiptLines.SelectMany(receiptLine => receiptLine.SerialIds).ToHashSet();

            if (serialIds.Any(id => !receivedSerials.Contains(id)))
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_NOT_FOUND,
                    "Every returned serial number must appear on a posted goods receipt for this purchase order line.",
                    new Dictionary<string, string> { ["serialIds"] = "Serial numbers must match a posted receipt." });
            }

            matchingReceiptLines = matchingReceiptLines
                .Where(receiptLine => receiptLine.SerialIds.Any(returnedSerials.Contains))
                .ToList();
        }

        var ownerships = matchingReceiptLines
            .Select(receiptLine => new
            {
                Ownership = string.IsNullOrWhiteSpace(receiptLine.Ownership)
                    ? "owned"
                    : receiptLine.Ownership.Trim().ToLowerInvariant(),
                receiptLine.OwnerPartyId
            })
            .Distinct()
            .ToList();

        if (ownerships.Count != 1)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_OWNERSHIP_INVALID,
                "The return must match a single ownership and owner party from the posted receipt.",
                new Dictionary<string, string> { ["ownership"] = "Select the lot or serials received under one owner." });
        }

        var ownership = ownerships[0].Ownership;
        var ownerPartyId = ownerships[0].OwnerPartyId;

        if (ownership == "consignment" && ownerPartyId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_OWNERSHIP_INVALID,
                "Consignment stock requires the owning party on the return.",
                new Dictionary<string, string> { ["ownerPartyId"] = "Required for consignment stock." });
        }

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Procurement", "purchase_return", order.LegalEntityId),
            cancellationToken);

        var purchaseReturnId = Guid.NewGuid();

        var purchaseReturn = new PurchaseReturn
        {
            Id = purchaseReturnId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = order.LegalEntityId,
            PurchaseOrderId = order.Id,
            Status = PurchaseReturnStatuses.Draft,
            StockPostingId = null,
            AccountingReference = null,
            CreatedBy = session.UserId,
            CreatedAt = now,
            PostedAt = null
        };

        var purchaseReturnLine = new PurchaseReturnLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PurchaseReturnId = purchaseReturn.Id,
            LineNumber = 1,
            PurchaseOrderLineId = orderLine.Id,
            ItemId = orderLine.ItemId,
            Quantity = returnQuantity,
            Uom = orderLine.Uom,
            ReasonCode = reasonCode,
            WarehouseId = body.WarehouseId,
            StorageLocationId = body.StorageLocationId,
            LotId = lotId,
            SerialIds = serialIds,
            Ownership = ownership,
            OwnerPartyId = ownerPartyId
        };

        database.PurchaseReturns.Add(purchaseReturn);
        database.PurchaseReturnLines.Add(purchaseReturnLine);
        ProcurementRequest.AddIdempotencyKey(
            database,
            tenantId,
            "purchase_return",
            idempotencyKey,
            fingerprint,
            purchaseReturn.Id,
            now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var existing = await ProcurementRequest.FindIdempotencyAsync(
                database,
                tenantId,
                "purchase_return",
                idempotencyKey,
                fingerprint,
                cancellationToken);

            if (existing is null)
            {
                throw;
            }

            var existingReturn = await PurchaseReturnQueries.FindAsync(database, tenantId, existing.ResourceId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase return matches the identifier.");

            if (existingReturn.Status == PurchaseReturnStatuses.Draft)
            {
                var replayedCompletion = await CompleteCoreAsync(database, scopeAuthorizer, stockMovements, purchaseReturnCrediting, auditTrail, tenantId, session.UserId, correlationId, existingReturn.Id, null, cancellationToken);
                context.SetVersionHeader(replayedCompletion.Version);
                return Results.Ok(replayedCompletion);
            }

            var replayedView = await PurchaseReturnQueries.ViewAsync(database, tenantId, existing.ResourceId, cancellationToken);
            context.SetVersionHeader(replayedView.Version);
            return Results.Ok(replayedView);
        }

        var completed = await CompleteCoreAsync(database, scopeAuthorizer, stockMovements, purchaseReturnCrediting, auditTrail, tenantId, session.UserId, correlationId, purchaseReturn.Id, null, cancellationToken);

        context.SetVersionHeader(completed.Version);
        return Results.Created($"/api/v1/purchase-returns/{purchaseReturn.Id}", completed);
    }

    internal static async Task<IResult> Complete(
        Guid purchaseReturnId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IPurchaseReturnCrediting purchaseReturnCrediting,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var correlationId = ProcurementRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        request.IdempotencyKey();

        var view = await CompleteCoreAsync(
            database,
            scopeAuthorizer,
            stockMovements,
            purchaseReturnCrediting,
            auditTrail,
            session.RequiredTenantId,
            session.UserId,
            correlationId,
            purchaseReturnId,
            request,
            cancellationToken);

        context.SetVersionHeader(view.Version);
        return Results.Ok(view);
    }

    private static async Task<PurchaseReturnView> CompleteCoreAsync(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IStockMovementPostings stockMovements,
        IPurchaseReturnCrediting purchaseReturnCrediting,
        IAuditTrail auditTrail,
        Guid tenantId,
        Guid actorUserId,
        string correlationId,
        Guid purchaseReturnId,
        HttpRequest? versionRequest,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.purchase_returns
            WHERE tenant_id = {tenantId} AND id = {purchaseReturnId}
            FOR UPDATE
            """,
            cancellationToken);

        var header = await database.PurchaseReturns
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == purchaseReturnId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase return matches the identifier.");
        var trackedHeader = header;
        var line = await database.PurchaseReturnLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseReturnId == header.Id)
            .OrderBy(x => x.LineNumber)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase return line matches the identifier.");

        await scopeAuthorizer.DemandWarehouse(ProcurementPermissions.ReturnManage, line.WarehouseId, cancellationToken);

        if (header.Status == PurchaseReturnStatuses.Completed)
        {
            return PurchaseReturnQueries.View(header, line);
        }

        if (versionRequest is not null)
        {
            versionRequest.RequireVersion(header.Version);
        }

        if (header.Status != PurchaseReturnStatuses.Draft)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RETURN_TRANSITION_INVALID,
                $"A purchase return in {header.Status} cannot be completed.",
                new Dictionary<string, string> { ["status"] = header.Status });
        }

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, header.PurchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");
        var orderLine = await database.PurchaseOrderLines
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.PurchaseOrderId == order.Id && x.Id == line.PurchaseOrderLineId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The purchase order line does not belong to this purchase order.");

        var alreadyReturned = await (
                from otherLine in database.PurchaseReturnLines
                join other in database.PurchaseReturns on otherLine.PurchaseReturnId equals other.Id
                where otherLine.TenantId == tenantId
                    && otherLine.PurchaseOrderLineId == orderLine.Id
                    && other.TenantId == tenantId
                    && other.Id != header.Id
                    && other.Status == PurchaseReturnStatuses.Completed
                select otherLine.Quantity)
            .SumAsync(cancellationToken);

        var returnable = Amounts.RoundQuantity(orderLine.ReceivedQuantity - alreadyReturned);

        if (line.Quantity > returnable)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RETURN_EXCEEDS,
                "The return quantity exceeds the received quantity minus the quantity already returned.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderLineId"] = orderLine.Id.ToString(),
                    ["returnable"] = returnable.ToString("0.000000", CultureInfo.InvariantCulture),
                    ["requested"] = line.Quantity.ToString("0.000000", CultureInfo.InvariantCulture)
                });
        }

        Guid stockPostingId;
        decimal? inventoryValue;

        if (header.StockPostingId is { } recordedPostingId)
        {
            stockPostingId = recordedPostingId;
            inventoryValue = await stockMovements.GetPostingTotalValueAsync(
                tenantId,
                order.LegalEntityId,
                stockPostingId,
                cancellationToken);
        }
        else
        {
            var movementLines = new List<StockMovementLine>(Math.Max(1, line.SerialIds.Length));

            if (line.SerialIds.Length > 0)
            {
                foreach (var serialId in line.SerialIds)
                {
                    movementLines.Add(new StockMovementLine(
                        orderLine.ItemId,
                        1m,
                        orderLine.Uom,
                        line.WarehouseId,
                        line.StorageLocationId,
                        orderLine.UnitPrice,
                        line.LotId,
                        serialId,
                        Ownership: line.Ownership,
                        OwnerPartyId: line.OwnerPartyId));
                }
            }
            else
            {
                movementLines.Add(new StockMovementLine(
                    orderLine.ItemId,
                    line.Quantity,
                    orderLine.Uom,
                    line.WarehouseId,
                    line.StorageLocationId,
                    orderLine.UnitPrice,
                    line.LotId,
                    Ownership: line.Ownership,
                    OwnerPartyId: line.OwnerPartyId));
            }

            var movement = await stockMovements.PostPurchaseReturnIssue(
                new StockMovementRequest(
                    $"purchase-return:{header.Id}",
                    order.LegalEntityId,
                    new DocumentReference("Procurement", "purchase_return", header.Id),
                    movementLines),
                cancellationToken);
            stockPostingId = movement.PostingId;
            inventoryValue = movement.TotalValue;

            var withPosting = trackedHeader with { StockPostingId = stockPostingId, Version = trackedHeader.Version + 1 };
            database.Entry(trackedHeader).CurrentValues.SetValues(withPosting);
            await database.SaveChangesAsync(cancellationToken);
            trackedHeader = withPosting;
            header = withPosting;
        }

        var credit = await purchaseReturnCrediting.CreditReturn(
            new PurchaseReturnCreditRequest(
                $"purchase-return-credit:{header.Id}",
                tenantId,
                actorUserId,
                order.LegalEntityId,
                order.SupplierId,
                order.Id,
                header.Id,
                orderLine.ItemId,
                line.Quantity,
                orderLine.Uom,
                orderLine.UnitPrice,
                orderLine.TaxCode,
                order.Currency,
                DateOnly.FromDateTime(now.UtcDateTime),
                line.ReasonCode,
                correlationId,
                inventoryValue),
            cancellationToken);

        var completed = trackedHeader with
        {
            Status = PurchaseReturnStatuses.Completed,
            AccountingReference = credit.DocumentNumber,
            PostedAt = now,
            Version = trackedHeader.Version + 1
        };
        database.Entry(trackedHeader).CurrentValues.SetValues(completed);
        await database.SaveChangesAsync(cancellationToken);
        header = completed;

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "PurchaseReturnPosted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    returnId = header.Id,
                    header.DocumentNumber,
                    purchaseOrderId = order.Id,
                    purchaseOrderLineId = orderLine.Id,
                    orderLine.ItemId,
                    quantity = line.Quantity,
                    uom = orderLine.Uom,
                    line.ReasonCode,
                    warehouseId = line.WarehouseId,
                    storageLocationId = line.StorageLocationId,
                    stockPostingId,
                    accountingReference = credit.DocumentNumber
                },
                now,
                correlationId));
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "posted",
                "PurchaseReturn",
                header.Id,
                header.LegalEntityId,
                null,
                new
                {
                    header.DocumentNumber,
                    purchaseOrderId = order.Id,
                    purchaseOrderLineId = orderLine.Id,
                    quantity = line.Quantity,
                    line.ReasonCode,
                    warehouseId = line.WarehouseId,
                    stockPostingId,
                    accountingReference = credit.DocumentNumber
                }),
            cancellationToken);

        return PurchaseReturnQueries.View(header, line);
    }

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? purchaseOrderId,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.PurchaseReturns
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (purchaseOrderId is { } orderId)
        {
            query = query.Where(x => x.PurchaseOrderId == orderId);
        }

        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(ProcurementPermissions.Read, entityId, cancellationToken);
            query = query.Where(x => x.LegalEntityId == entityId);
        }
        else
        {
            var candidateEntityIds = await query
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntityIds = await scopeAuthorizer.AllowedLegalEntityIds(
                ProcurementPermissions.Read,
                candidateEntityIds,
                cancellationToken);
            query = query.Where(x => allowedEntityIds.Contains(x.LegalEntityId));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();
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
            : await database.PurchaseReturnLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.PurchaseReturnId))
                .ToListAsync(cancellationToken);

        var byReturn = lineRows
            .GroupBy(x => x.PurchaseReturnId)
            .ToDictionary(x => x.Key, x => x.OrderBy(line => line.LineNumber).First());

        var views = rows
            .Where(row => byReturn.ContainsKey(row.Id))
            .Select(row => PurchaseReturnQueries.View(row, byReturn[row.Id]))
            .ToList();

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<PurchaseReturnView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid purchaseReturnId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        var purchaseReturn = await PurchaseReturnQueries.FindAsync(
            database,
            session.RequiredTenantId,
            purchaseReturnId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase return matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, purchaseReturn.LegalEntityId, cancellationToken);

        var lines = await PurchaseReturnQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            purchaseReturnId,
            cancellationToken);

        context.SetVersionHeader(purchaseReturn.Version);
        return Results.Ok(PurchaseReturnQueries.View(purchaseReturn, lines.First()));
    }
}
