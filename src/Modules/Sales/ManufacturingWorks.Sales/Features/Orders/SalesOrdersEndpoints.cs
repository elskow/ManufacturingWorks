using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class SalesOrdersEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        IStockReservations reservations,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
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
        SalesOrderQueries.EnsureStatus(status);

        var query = database.SalesOrders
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

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.SalesOrderLines
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.SalesOrderId))
                .ToListAsync(cancellationToken);

        var byOrder = lineRows.GroupBy(x => x.SalesOrderId).ToDictionary(x => x.Key, x => x.ToList());
        var views = new List<SalesOrderView>(rows.Count);
        var changed = false;

        foreach (var row in rows)
        {
            var projection = await SalesReservations.ReconcileAsync(
                database,
                reservations,
                tenantId,
                row,
                byOrder.GetValueOrDefault(row.Id, []),
                cancellationToken);
            changed |= projection.Changed;
            views.Add(SalesOrderQueries.View(row, projection.Lines));
        }

        if (changed)
        {
            await database.SaveChangesAsync(cancellationToken);
        }

        return Results.Ok(new PageView<SalesOrderView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateSalesOrderRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IWarehouseDirectory warehouses,
        ILotContextReader lotContexts,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ICustomerCreditSettings customerCreditSettings,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var (order, lines) = await CreateCoreAsync(
            body,
            database,
            scopeAuthorizer,
            legalEntities,
            partners,
            warehouses,
            lotContexts,
            items,
            priceResolver,
            uomConverter,
            customerCreditSettings,
            numbering,
            auditTrail,
            httpContextAccessor,
            configuration,
            principal,
            context,
            cancellationToken);

        return Results.Created(
            $"/api/v1/sales-orders/{order.Id}",
            SalesOrderQueries.View(order, lines));
    }

    internal static async Task<(SalesOrder Order, List<SalesOrderLine> Lines)> CreateCoreAsync(
        CreateSalesOrderRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IWarehouseDirectory warehouses,
        ILotContextReader lotContexts,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ICustomerCreditSettings customerCreditSettings,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty || body.CustomerId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity and a customer are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["customerId"] = "Required.",
                });
        }

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, body.LegalEntityId, cancellationToken);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A sales order requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.SALES_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        await SalesPartners.EnsureCustomerAsync(
            partners,
            customerCreditSettings,
            tenantId,
            body.CustomerId,
            body.LegalEntityId,
            cancellationToken);

        SalesPartners.EnsureIntercompanyPair(
            body.CounterpartLegalEntityId,
            body.IntercompanyPurchaseOrderId,
            "intercompanyPurchaseOrderId");

        if (body.CounterpartLegalEntityId is { } counterpartEntityId)
        {
            await SalesPartners.EnsureIntercompanyAsync(
                partners,
                tenantId,
                body.CustomerId,
                counterpartEntityId,
                body.LegalEntityId,
                cancellationToken);
        }

        Quotation? quotation = null;
        QuotationRevision? quotationRevision = null;
        List<QuotationRevisionLine> quotationLines = [];

        if (body.SourceQuotationId is { } quotationId)
        {
            quotation = await QuotationQueries.FindAsync(database, tenantId, quotationId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");

            if (quotation.LegalEntityId != body.LegalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No quotation matches the identifier in the legal entity.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotationId.ToString() });
            }

            if (quotation.CustomerId != body.CustomerId)
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUOTATION_MISMATCH,
                    "The quotation belongs to another customer.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotationId.ToString() });
            }

            if (quotation.Status != QuotationStatuses.Accepted)
            {
                throw new Rejection(
                    RejectionCodes.SALES_QUOTATION_NOT_ACCEPTED,
                    "A sales order can cite only an accepted quotation.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotationId.ToString() });
            }

            quotationRevision = await QuotationQueries.CurrentRevisionAsync(database, tenantId, quotation, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
            quotationLines = await QuotationQueries.LinesAsync(database, tenantId, quotationRevision.Id, cancellationToken);
        }

        var orderDate = Format.EnsureDate(body.OrderDate, "orderDate");
        var requestedDeliveryDate = Format.EnsureDate(body.RequestedDeliveryDate, "requestedDeliveryDate");
        var customerPurchaseOrderNumber = Format.Text(
            body.CustomerPurchaseOrderNumber,
            "customerPurchaseOrderNumber",
            64,
            false);
        DateOnly? customerPurchaseOrderDate = null;

        if (body.CustomerPurchaseOrderDate is { } purchaseOrderDate)
        {
            if (purchaseOrderDate == default)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "customerPurchaseOrderDate is not a valid date.",
                    new Dictionary<string, string> { ["customerPurchaseOrderDate"] = "A calendar date is required." });
            }

            customerPurchaseOrderDate = purchaseOrderDate;
        }

        var shipTo = SalesShipTo.Parse(body.ShipTo, "shipTo");
        var maxDiscount = SalesSettings.MaxDiscountPercent(configuration);
        var orderId = Guid.NewGuid();
        var lines = new List<SalesOrderLine>(body.Lines.Count);
        var usedQuotationLineIds = new HashSet<Guid>();

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var payload = body.Lines[index];
            var field = $"lines[{index}]";

            if (payload.ItemId == Guid.Empty || payload.WarehouseId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every line requires an item and a warehouse.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.itemId"] = "Required.",
                        [$"{field}.warehouseId"] = "Required.",
                    });
            }

            var settings = await SalesItems.RequireSellableSettingsAsync(items, tenantId, payload.ItemId, body.LegalEntityId, cancellationToken);
            var quantity = SalesFormat.ParseQuantity(payload.Quantity, payload.Uom ?? settings.SalesUomCode, $"{field}.quantity");
            var (itemSnapshot, baseQuantity, baseUom) = await SalesItems.BaseAsync(
                items,
                uomConverter,
                tenantId,
                payload.ItemId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);
            SalesItems.EnsureTrackingShape(
                itemSnapshot,
                baseQuantity,
                payload.LotId,
                payload.SerialId,
                field);
            await SalesOrderLineValidation.EnsureWarehouseAsync(
                warehouses,
                scopeAuthorizer,
                SalesPermissions.OrderManage,
                tenantId,
                body.LegalEntityId,
                payload.WarehouseId,
                payload.StorageLocationId,
                field,
                cancellationToken);
            await SalesOrderLineValidation.EnsureLotAsync(
                lotContexts,
                body.LegalEntityId,
                payload.ItemId,
                payload.LotId,
                field,
                cancellationToken);
            var requiredDate = Format.EnsureDate(
                payload.RequiredDate ?? body.RequestedDeliveryDate,
                $"{field}.requiredDate");

            QuotationRevisionLine? quoted = null;

            if (quotation is not null)
            {
                quoted = quotationLines.FirstOrDefault(x => x.ItemId == payload.ItemId && !usedQuotationLineIds.Contains(x.Id));

                if (quoted is null)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_QUOTATION_MISMATCH,
                        "Every line of a quotation-derived order must match a line of the source quotation.",
                        new Dictionary<string, string>
                        {
                            ["sourceQuotationId"] = quotation.Id.ToString(),
                            [$"{field}.itemId"] = payload.ItemId.ToString(),
                        });
                }

                usedQuotationLineIds.Add(quoted.Id);
            }

            decimal unitPrice;
            string priceSource;
            Guid? priceReferenceId;
            string? priceListCode;
            decimal? priceBreakMinimumQuantity;
            string currency;
            decimal discount;
            var appliedMaxDiscount = maxDiscount;
            var overrideActorId = (Guid?)null;
            var overrideReason = (string?)null;

            if (quoted is not null)
            {
                discount = SalesFormat.ParseDiscount(payload.DiscountPercent, $"{field}.discountPercent");

                if (discount > 0)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DISCOUNT_INVALID,
                        "A quotation-derived order line may not carry a discount.",
                        new Dictionary<string, string> { [$"{field}.discountPercent"] = "Not permitted for a quotation-derived line." });
                }

                unitPrice = quoted.Quantity == 0
                    ? quoted.UnitPrice
                    : Amounts.RoundMoney(quoted.LineAmount / quoted.Quantity);
                priceSource = quoted.PriceSource;
                priceReferenceId = quoted.PriceReferenceId;
                priceListCode = quoted.PriceListCode;
                priceBreakMinimumQuantity = quoted.PriceBreakMinimumQuantity;
                currency = quoted.Currency;
            }
            else
            {
                if (payload.UnitPrice is not null)
                {
                    var parsed = SalesFormat.ParsePrice(payload.UnitPrice, entity.BaseCurrency, $"{field}.unitPrice");
                    unitPrice = SalesItems.ConvertedUnitPrice(quantity.Value, baseQuantity, parsed.Amount);
                    currency = parsed.Currency;
                    priceSource = SalesSources.Manual;
                    priceReferenceId = null;
                    priceListCode = null;
                    priceBreakMinimumQuantity = null;
                }
                else
                {
                    var resolved = await SalesPricing.ResolveAsync(
                        priceResolver,
                        tenantId,
                        body.LegalEntityId,
                        body.CustomerId,
                        payload.ItemId,
                        orderDate,
                        quantity.Value,
                        quantity.Uom,
                        entity.BaseCurrency,
                        $"{field}.unitPrice",
                        cancellationToken);
                    unitPrice = SalesItems.ConvertedUnitPrice(quantity.Value, baseQuantity, resolved.UnitPrice);
                    currency = resolved.CurrencyCode;
                    priceSource = resolved.Source;
                    priceReferenceId = resolved.ReferenceId;
                    priceListCode = resolved.PriceListCode;
                    priceBreakMinimumQuantity = resolved.PriceBreakMinimumQuantity;
                }

                discount = SalesFormat.ParseDiscount(payload.DiscountPercent, $"{field}.discountPercent");

                if (discount > appliedMaxDiscount)
                {
                    if (!await scopeAuthorizer.Allows(SalesPermissions.DiscountOverride, body.LegalEntityId, cancellationToken))
                    {
                        throw new Rejection(
                            RejectionCodes.SALES_DISCOUNT_OVERRIDE_REQUIRED,
                            $"The discount exceeds the configured maximum of {appliedMaxDiscount:0.0000} percent.",
                            new Dictionary<string, string> { [$"{field}.discountPercent"] = "Requires sales.discount.override." });
                    }

                    overrideReason = Format.Text(
                        payload.DiscountOverrideReason,
                        $"{field}.discountOverrideReason",
                        500,
                        true);
                    overrideActorId = session.UserId;
                }
            }

            var lineAmount = SalesFormat.LineAmount(baseQuantity, unitPrice, discount);

            if (quoted is not null && baseQuantity == quoted.Quantity)
            {
                lineAmount = quoted.LineAmount;
            }

            lines.Add(new SalesOrderLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                SalesOrderId = orderId,
                LineNumber = index + 1,
                SourceQuotationLineId = quoted?.Id,
                ItemId = payload.ItemId,
                WarehouseId = payload.WarehouseId,
                StorageLocationId = payload.StorageLocationId,
                LotId = payload.LotId,
                SerialId = payload.SerialId,
                Uom = baseUom,
                RequiredDate = requiredDate,
                OrderedQuantity = baseQuantity,
                ReservedQuantity = 0,
                DeliveredQuantity = 0,
                InvoicedQuantity = 0,
                ReturnedQuantity = 0,
                CancelledQuantity = 0,
                BackorderQuantity = baseQuantity,
                UnitPrice = unitPrice,
                PriceSource = priceSource,
                PriceReferenceId = priceReferenceId,
                PriceListCode = priceListCode,
                PriceBreakMinimumQuantity = priceBreakMinimumQuantity,
                DiscountPercent = discount,
                AppliedMaxDiscountPercent = appliedMaxDiscount,
                DiscountOverrideActorId = overrideActorId,
                DiscountOverrideReason = overrideReason,
                Currency = currency,
                LineAmount = lineAmount,
                InvoicedAmount = 0,
            });
        }

        var total = Amounts.RoundMoney(lines.Sum(x => x.LineAmount));

        if (quotation is not null
            && (usedQuotationLineIds.Count != quotationLines.Count || total != quotation.TotalAmount))
        {
            throw new Rejection(
                RejectionCodes.SALES_QUOTATION_MISMATCH,
                "A quotation-derived order must contain every quotation line and total the quoted amount.",
                new Dictionary<string, string>
                {
                    ["sourceQuotationId"] = quotation.Id.ToString(),
                    ["totalAmount"] = Format.MoneyValue(total),
                    ["quotationTotalAmount"] = Format.MoneyValue(quotation.TotalAmount),
                });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (quotation is not null)
        {
            var lockedQuotation = await QuotationQueries.LockAsync(database, tenantId, quotation.Id, cancellationToken);

            if (lockedQuotation.Status != QuotationStatuses.Accepted
                || quotationRevision is null
                || lockedQuotation.CurrentRevisionId != quotationRevision.Id)
            {
                if (quotationRevision is not null && lockedQuotation.CurrentRevisionId != quotationRevision.Id)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_QUOTATION_REVISION_SUPERSEDED,
                        "The accepted quotation revision has been superseded.",
                        new Dictionary<string, string> { ["currentRevisionId"] = lockedQuotation.CurrentRevisionId.ToString() });
                }

                throw new Rejection(
                    RejectionCodes.SALES_QUOTATION_NOT_ACCEPTED,
                    "A sales order can cite only an accepted quotation.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotation.Id.ToString() });
            }

            var alreadyConverted = await database.SalesOrders
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId && x.SourceQuotationId == quotation.Id,
                    cancellationToken);

            if (alreadyConverted)
            {
                throw new Rejection(
                    SalesRejections.QuotationAlreadyConverted,
                    "The accepted quotation has already been converted to a sales order.",
                    new Dictionary<string, string> { ["sourceQuotationId"] = quotation.Id.ToString() });
            }
        }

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
            CounterpartLegalEntityId = body.CounterpartLegalEntityId,
            IntercompanyPurchaseOrderId = body.IntercompanyPurchaseOrderId,
            SourceQuotationId = body.SourceQuotationId,
            CustomerPurchaseOrderNumber = customerPurchaseOrderNumber.Length == 0 ? null : customerPurchaseOrderNumber,
            CustomerPurchaseOrderDate = customerPurchaseOrderDate,
            ShipToName = shipTo?.Name,
            ShipToLine1 = shipTo?.Line1,
            ShipToLine2 = shipTo?.Line2,
            ShipToCity = shipTo?.City,
            ShipToPostalCode = shipTo?.PostalCode,
            ShipToCountryCode = shipTo?.CountryCode,
            ShipToContactName = shipTo?.ContactName,
            ShipToContactEmail = shipTo?.ContactEmail,
            ShipToContactPhone = shipTo?.ContactPhone,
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
                    order.CustomerPurchaseOrderNumber,
                    order.CustomerPurchaseOrderDate,
                    shipTo = SalesShipTo.View(
                        shipTo?.Name,
                        shipTo?.Line1,
                        shipTo?.Line2,
                        shipTo?.City,
                        shipTo?.PostalCode,
                        shipTo?.CountryCode,
                        shipTo?.ContactName,
                        shipTo?.ContactEmail,
                        shipTo?.ContactPhone),
                    order.OrderDate,
                    order.RequestedDeliveryDate,
                    order.Currency,
                    order.TotalAmount,
                    lines = lines.Select(x => new
                    {
                        x.SourceQuotationLineId,
                        x.ItemId,
                        x.WarehouseId,
                        quantity = x.OrderedQuantity,
                        x.LotId,
                        x.SerialId,
                        x.Uom,
                        x.UnitPrice,
                        x.PriceSource,
                        x.PriceReferenceId,
                        x.PriceListCode,
                        x.PriceBreakMinimumQuantity,
                        x.DiscountPercent,
                        x.RequiredDate,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (quotation is not null
            && DatabaseErrors.IsUniqueViolation(exception)
            && string.Equals(
                DatabaseErrors.UniqueViolationConstraint(exception),
                SalesIndexes.SourceQuotation,
                StringComparison.Ordinal))
        {
            throw new Rejection(
                SalesRejections.QuotationAlreadyConverted,
                "The accepted quotation has already been converted to a sales order.",
                new Dictionary<string, string> { ["sourceQuotationId"] = quotation.Id.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                null,
                new { order.DocumentNumber, order.CustomerId, order.TotalAmount, lineCount = lines.Count }),
            cancellationToken);

        context.SetVersionHeader(order.Version);
        return (order, lines);
    }

    internal static async Task<IResult> LinkPurchaseOrder(
        Guid salesOrderId,
        LinkIntercompanyPurchaseOrderRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IBusinessPartnerDirectory partners,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body is null || body.PurchaseOrderId is not { } purchaseOrderId || purchaseOrderId == Guid.Empty
            || body.CounterpartLegalEntityId is not { } counterpartEntityId || counterpartEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An intercompany link names the purchase order and its legal entity.",
                new Dictionary<string, string>
                {
                    ["purchaseOrderId"] = "Required.",
                    ["counterpartLegalEntityId"] = "Required.",
                });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status is SalesOrderStatuses.Cancelled or SalesOrderStatuses.Rejected)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A cancelled or rejected sales order cannot be linked.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        if (order.IntercompanyPurchaseOrderId is { } existing
            && (existing != purchaseOrderId || order.CounterpartLegalEntityId != counterpartEntityId))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The sales order is already linked to another purchase order.",
                new Dictionary<string, string> { ["purchaseOrderId"] = existing.ToString() });
        }

        await SalesPartners.EnsureIntercompanyAsync(
            partners,
            tenantId,
            order.CustomerId,
            counterpartEntityId,
            order.LegalEntityId,
            cancellationToken);

        var updated = order with
        {
            IntercompanyPurchaseOrderId = purchaseOrderId,
            CounterpartLegalEntityId = counterpartEntityId,
            Version = order.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "intercompany.linked",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { order.IntercompanyPurchaseOrderId, order.CounterpartLegalEntityId },
                new { updated.IntercompanyPurchaseOrderId, updated.CounterpartLegalEntityId }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        context.SetVersionHeader(updated.Version);
        var lines = await SalesOrderQueries.LinesAsync(database, tenantId, salesOrderId, cancellationToken);
        return Results.Ok(SalesOrderQueries.View(updated, lines));
    }

    internal static async Task<IResult> Get(
        Guid salesOrderId,
        SalesDbContext database,
        IStockReservations reservations,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var order = await SalesOrderQueries.FindAsync(
            database,
            session.RequiredTenantId,
            salesOrderId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales order matches the identifier.");

        await scopeAuthorizer.Demand(SalesPermissions.Read, order.LegalEntityId, cancellationToken);

        var lines = await SalesOrderQueries.TrackedLinesAsync(
            database,
            session.RequiredTenantId,
            salesOrderId,
            cancellationToken);
        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            session.RequiredTenantId,
            order,
            lines,
            cancellationToken);

        if (projection.Changed)
        {
            await database.SaveChangesAsync(cancellationToken);
        }

        context.SetVersionHeader(order.Version);
        return Results.Ok(SalesOrderQueries.View(order, projection.Lines));
    }
}
