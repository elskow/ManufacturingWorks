using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class SalesOrderAmendmentEndpoints
{
    private const string Operation = SalesRejections.AmendmentOperation;

    private sealed record ReservationPlan(
        Guid LineId,
        Guid ItemId,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        decimal Quantity,
        string Uom);

    internal static async Task<IResult> Amend(
        Guid salesOrderId,
        AmendSalesOrderRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        ICreditExposureReader creditExposure,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        IWarehouseDirectory warehouses,
        ILotContextReader lotContexts,
        IInventorySettingsReader inventorySettings,
        IStockReservations reservations,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An amendment requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var reason = Format.Text(body.Reason, "reason", 500, true);
        var idempotencyKey = request.IdempotencyKey();
        var fingerprint = SalesRequest.Fingerprint(new
        {
            salesOrderId,
            reason = body.Reason,
            lines = body.Lines,
            creditOverrideReason = body.CreditOverrideReason,
        });

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var replay = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == Operation && x.Key == idempotencyKey,
                cancellationToken);

        if (replay is not null)
        {
            if (!string.Equals(replay.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.SALES_IDEMPOTENCY_KEY_REUSED,
                    "The idempotency key was used for another amendment request.",
                    new Dictionary<string, string> { ["Idempotency-Key"] = "Use a new key for another payload." });
            }

            var replayOrder = await SalesOrderQueries.FindAsync(database, tenantId, salesOrderId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales order matches the identifier.");
            await scopeAuthorizer.Demand(SalesPermissions.OrderManage, replayOrder.LegalEntityId, cancellationToken);
            var replayLines = await SalesOrderQueries.LinesAsync(database, tenantId, salesOrderId, cancellationToken);
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(replayOrder.Version);
            return Results.Ok(SalesOrderQueries.View(replayOrder, replayLines));
        }

        var order = await SalesOrderQueries.LockAsync(database, tenantId, salesOrderId, cancellationToken);
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, order.LegalEntityId, cancellationToken);
        request.RequireVersion(order.Version);
        var previousVersion = order.Version;
        var previousStatus = order.Status;
        var previousTotalAmount = order.TotalAmount;

        if (order.CreditDecision == "blocked" && order.CreditOverrideActorId is null)
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_AMENDMENT_BLOCKED,
                "The order has an unapproved credit hold and cannot be amended.",
                new Dictionary<string, string> { ["creditDecision"] = order.CreditDecision ?? "blocked" });
        }

        if (order.Status is not (SalesOrderStatuses.Draft
            or SalesOrderStatuses.Confirmed
            or SalesOrderStatuses.PartiallyReserved
            or SalesOrderStatuses.Reserved))
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_AMENDMENT_BLOCKED,
                $"A sales order in {order.Status} cannot be amended.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var hasDeliveries = await database.DeliveryRequests
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.SalesOrderId == salesOrderId, cancellationToken);
        var hasInvoiceRequests = await database.CustomerInvoiceRequests
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.SalesOrderId == salesOrderId, cancellationToken);

        if (hasDeliveries || hasInvoiceRequests)
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_AMENDMENT_BLOCKED,
                "The order has deliveries or invoice requests and cannot be amended.",
                new Dictionary<string, string>
                {
                    ["deliveries"] = hasDeliveries ? "true" : "false",
                    ["invoices"] = hasInvoiceRequests ? "true" : "false",
                });
        }

        var trackedLines = await SalesOrderQueries.LockLinesAsync(database, tenantId, salesOrderId, cancellationToken);

        if (trackedLines.Any(x => x.DeliveredQuantity > 0 || x.InvoicedQuantity > 0 || x.ReturnedQuantity > 0))
        {
            throw new Rejection(
                RejectionCodes.SALES_ORDER_AMENDMENT_BLOCKED,
                "The order has delivered or invoiced quantity and cannot be amended.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        var projection = await SalesReservations.ReconcileAsync(
            database,
            reservations,
            tenantId,
            order,
            trackedLines,
            cancellationToken);
        var reconciledLines = projection.Lines.ToList();
        var reconciledById = reconciledLines.ToDictionary(x => x.Id);
        var rowsByLine = projection.Rows
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var entity = await legalEntities.Get(order.LegalEntityId, cancellationToken);
        var maxDiscount = SalesSettings.MaxDiscountPercent(configuration);
        var seenLineIds = new HashSet<Guid>();
        var targetOrder = new List<Guid>();
        var targetById = new Dictionary<Guid, SalesOrderLine>();
        var removeExistingIds = new HashSet<Guid>();
        var rowsToRelease = new List<SalesOrderLineReservation>();
        var reservePlans = new List<ReservationPlan>();

        foreach (var payload in body.Lines)
        {
            if (payload.SalesOrderLineId is { } requestedId && requestedId != Guid.Empty)
            {
                if (!seenLineIds.Add(requestedId))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "Each sales order line may appear only once in an amendment.",
                        new Dictionary<string, string> { ["salesOrderLineId"] = "Duplicate line." });
                }

                if (!reconciledById.ContainsKey(requestedId))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "No sales order line matches the identifier.",
                        new Dictionary<string, string> { ["salesOrderLineId"] = requestedId.ToString() });
                }
            }

            var index = targetOrder.Count;
            var field = $"lines[{index}]";
            var existing = payload.SalesOrderLineId is { } existingId && existingId != Guid.Empty
                ? reconciledById[existingId]
                : null;
            var itemId = payload.ItemId ?? existing?.ItemId ?? Guid.Empty;
            var warehouseId = payload.WarehouseId ?? existing?.WarehouseId ?? Guid.Empty;

            if (itemId == Guid.Empty || warehouseId == Guid.Empty)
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

            var settings = await SalesItems.RequireSellableSettingsAsync(
                items,
                tenantId,
                itemId,
                order.LegalEntityId,
                cancellationToken);
            decimal requestedQuantity;
            string requestedUom;

            if (payload.Quantity is { } quantityPayload && !string.IsNullOrWhiteSpace(quantityPayload.Value))
            {
                var parsed = SalesFormat.ParseQuantity(
                    quantityPayload,
                    payload.Uom ?? existing?.Uom ?? settings.SalesUomCode,
                    $"{field}.quantity");
                requestedQuantity = parsed.Value;
                requestedUom = parsed.Uom;
            }
            else if (existing is not null)
            {
                var fallbackUom = payload.Uom ?? existing.Uom;
                var parsed = SalesFormat.ParseQuantity(
                    new QuantityPayload(Format.QuantityValue(existing.OrderedQuantity), fallbackUom),
                    fallbackUom,
                    $"{field}.quantity");
                requestedQuantity = parsed.Value;
                requestedUom = parsed.Uom;
            }
            else
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A quantity value is required.",
                    new Dictionary<string, string> { [$"{field}.quantity.value"] = "A decimal quantity is required." });
            }

            var (itemSnapshot, baseQuantity, baseUom) = await SalesItems.BaseAsync(
                items,
                uomConverter,
                tenantId,
                itemId,
                requestedQuantity,
                requestedUom,
                cancellationToken);
            var warehouseChanged = existing is not null && existing.WarehouseId != warehouseId;
            var storageLocationId = payload.StorageLocationId
                ?? (existing is not null && !warehouseChanged ? existing.StorageLocationId : null);
            var lotId = payload.LotId
                ?? (existing is not null && existing.ItemId == itemId ? existing.LotId : null);
            var serialId = payload.SerialId
                ?? (existing is not null && existing.ItemId == itemId ? existing.SerialId : null);
            SalesItems.EnsureTrackingShape(itemSnapshot, baseQuantity, lotId, serialId, field);
            await SalesOrderLineValidation.EnsureWarehouseAsync(
                warehouses,
                scopeAuthorizer,
                SalesPermissions.OrderManage,
                tenantId,
                order.LegalEntityId,
                warehouseId,
                storageLocationId,
                field,
                cancellationToken);
            await SalesOrderLineValidation.EnsureLotAsync(
                lotContexts,
                order.LegalEntityId,
                itemId,
                lotId,
                field,
                cancellationToken);
            var requiredDate = payload.RequiredDate is { } providedDate && providedDate != default
                ? providedDate
                : existing?.RequiredDate ?? order.RequestedDeliveryDate;
            var fulfilled = existing is null
                ? 0m
                : Math.Max(existing.DeliveredQuantity, existing.InvoicedQuantity);
            var existingReserved = existing?.ReservedQuantity ?? 0m;
            var existingCancelled = existing?.CancelledQuantity ?? 0m;
            var minimumQuantity = Amounts.RoundQuantity(existingReserved + fulfilled + existingCancelled);

            if (existing is not null && baseQuantity < minimumQuantity)
            {
                throw new Rejection(
                    RejectionCodes.SALES_ORDER_QUANTITY_BELOW_COMMITTED,
                    "The ordered quantity cannot be reduced below reserved, delivered, or cancelled quantity.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.quantity"] = Format.QuantityValue(baseQuantity),
                        ["committedQuantity"] = Format.QuantityValue(minimumQuantity),
                        ["reservedQuantity"] = Format.QuantityValue(existingReserved),
                        ["deliveredQuantity"] = Format.QuantityValue(existing.DeliveredQuantity),
                    });
            }

            var keyChanged = existing is not null
                && (existing.ItemId != itemId
                    || existing.WarehouseId != warehouseId
                    || existing.StorageLocationId != storageLocationId
                    || existing.LotId != lotId
                    || existing.SerialId != serialId);
            var pricingChanged = existing is null
                || existing.ItemId != itemId
                || Amounts.RoundQuantity(existing.OrderedQuantity) != baseQuantity
                || !string.Equals(existing.Uom, baseUom, StringComparison.OrdinalIgnoreCase);
            decimal unitPrice;
            string priceSource;
            Guid? priceReferenceId;
            string? priceListCode;
            decimal? priceBreakMinimumQuantity;
            string currency;

            if (existing is not null
                && !pricingChanged
                && payload.UnitPrice is null
                && string.Equals(existing.Uom, baseUom, StringComparison.OrdinalIgnoreCase))
            {
                unitPrice = existing.UnitPrice;
                priceSource = existing.PriceSource;
                priceReferenceId = existing.PriceReferenceId;
                priceListCode = existing.PriceListCode;
                priceBreakMinimumQuantity = existing.PriceBreakMinimumQuantity;
                currency = existing.Currency;
            }
            else if (payload.UnitPrice is not null)
            {
                var parsed = SalesFormat.ParsePrice(payload.UnitPrice, entity.BaseCurrency, $"{field}.unitPrice");
                var converted = SalesItems.ConvertedUnitPrice(requestedQuantity, baseQuantity, parsed.Amount);

                if (existing is not null
                    && !pricingChanged
                    && converted == existing.UnitPrice
                    && string.Equals(parsed.Currency, existing.Currency, StringComparison.OrdinalIgnoreCase))
                {
                    unitPrice = existing.UnitPrice;
                    priceSource = existing.PriceSource;
                    priceReferenceId = existing.PriceReferenceId;
                    priceListCode = existing.PriceListCode;
                    priceBreakMinimumQuantity = existing.PriceBreakMinimumQuantity;
                    currency = existing.Currency;
                }
                else
                {
                    unitPrice = converted;
                    priceSource = SalesSources.Manual;
                    priceReferenceId = null;
                    priceListCode = null;
                    priceBreakMinimumQuantity = null;
                    currency = parsed.Currency;
                }
            }
            else
            {
                var resolved = await SalesPricing.ResolveAsync(
                    priceResolver,
                    tenantId,
                    order.LegalEntityId,
                    order.CustomerId,
                    itemId,
                    order.OrderDate,
                    requestedQuantity,
                    requestedUom,
                    entity.BaseCurrency,
                    $"{field}.unitPrice",
                    cancellationToken);
                unitPrice = SalesItems.ConvertedUnitPrice(requestedQuantity, baseQuantity, resolved.UnitPrice);
                priceSource = resolved.Source;
                priceReferenceId = resolved.ReferenceId;
                priceListCode = resolved.PriceListCode;
                priceBreakMinimumQuantity = resolved.PriceBreakMinimumQuantity;
                currency = resolved.CurrencyCode;
            }

            var discount = payload.DiscountPercent is not null
                ? SalesFormat.ParseDiscount(payload.DiscountPercent, $"{field}.discountPercent")
                : existing?.DiscountPercent ?? 0m;
            var sameDiscount = existing is not null && discount == existing.DiscountPercent;
            Guid? overrideActorId = null;
            string? overrideReason = null;

            if (discount > maxDiscount)
            {
                if (existing is not null
                    && sameDiscount
                    && existing.DiscountOverrideActorId is not null)
                {
                    overrideActorId = existing.DiscountOverrideActorId;
                    overrideReason = existing.DiscountOverrideReason;
                }
                else
                {
                    if (!await scopeAuthorizer.Allows(SalesPermissions.DiscountOverride, order.LegalEntityId, cancellationToken))
                    {
                        throw new Rejection(
                            RejectionCodes.SALES_DISCOUNT_OVERRIDE_REQUIRED,
                            $"The discount exceeds the configured maximum of {maxDiscount:0.0000} percent.",
                            new Dictionary<string, string> { [$"{field}.discountPercent"] = "Requires sales.discount.override." });
                    }

                    var providedReason = Format.Text(payload.DiscountOverrideReason, $"{field}.discountOverrideReason", 500, false);
                    overrideActorId = session.UserId;
                    overrideReason = providedReason.Length == 0 ? reason : providedReason;
                }
            }
            else if (existing is not null && sameDiscount)
            {
                overrideActorId = existing.DiscountOverrideActorId;
                overrideReason = existing.DiscountOverrideReason;
            }

            var releasedReserved = keyChanged ? existingReserved : 0m;
            var reservedQuantity = keyChanged ? 0m : existingReserved;
            var lineId = existing?.Id ?? Guid.NewGuid();
            var updatedLine = new SalesOrderLine
            {
                Id = lineId,
                TenantId = tenantId,
                SalesOrderId = order.Id,
                LineNumber = index + 1,
                SourceQuotationLineId = existing is not null && existing.ItemId == itemId
                    ? existing.SourceQuotationLineId
                    : null,
                ItemId = itemId,
                WarehouseId = warehouseId,
                StorageLocationId = storageLocationId,
                LotId = lotId,
                SerialId = serialId,
                Uom = baseUom,
                RequiredDate = requiredDate,
                OrderedQuantity = baseQuantity,
                ReservedQuantity = reservedQuantity,
                DeliveredQuantity = existing?.DeliveredQuantity ?? 0m,
                InvoicedQuantity = existing?.InvoicedQuantity ?? 0m,
                ReturnedQuantity = existing?.ReturnedQuantity ?? 0m,
                CancelledQuantity = existing?.CancelledQuantity ?? 0m,
                BackorderQuantity = Math.Max(
                    0,
                    Amounts.RoundQuantity(baseQuantity - reservedQuantity - fulfilled - existingCancelled)),
                ReservationId = keyChanged ? null : existing?.ReservationId,
                UnitPrice = unitPrice,
                PriceSource = priceSource,
                PriceReferenceId = priceReferenceId,
                PriceListCode = priceListCode,
                PriceBreakMinimumQuantity = priceBreakMinimumQuantity,
                DiscountPercent = discount,
                AppliedMaxDiscountPercent = maxDiscount,
                DiscountOverrideActorId = overrideActorId,
                DiscountOverrideReason = overrideReason,
                Currency = currency,
                LineAmount = SalesFormat.LineAmount(baseQuantity, unitPrice, discount),
                InvoicedAmount = existing?.InvoicedAmount ?? 0m,
            };

            if (keyChanged && existing is not null && existingReserved > 0)
            {
                if (rowsByLine.TryGetValue(existing.Id, out var existingRows))
                {
                    rowsToRelease.AddRange(existingRows);
                }
            }

            var targetReserve = existing is null
                ? baseQuantity
                : keyChanged
                    ? Amounts.RoundQuantity(releasedReserved + Math.Max(0, baseQuantity - existing.OrderedQuantity))
                    : Math.Max(0, baseQuantity - existing.OrderedQuantity);

            if (order.Status != SalesOrderStatuses.Draft
                && settings.StockManaged
                && storageLocationId is { } locationId
                && targetReserve > 0)
            {
                reservePlans.Add(new ReservationPlan(
                    lineId,
                    itemId,
                    warehouseId,
                    locationId,
                    lotId,
                    serialId,
                    targetReserve,
                    baseUom));
            }

            targetById[lineId] = updatedLine;
            targetOrder.Add(lineId);
        }

        foreach (var existing in reconciledLines)
        {
            if (seenLineIds.Contains(existing.Id))
            {
                continue;
            }

            var minimumQuantity = Amounts.RoundQuantity(
                existing.ReservedQuantity + Math.Max(existing.DeliveredQuantity, existing.InvoicedQuantity) + existing.CancelledQuantity);

            if (minimumQuantity > 0)
            {
                throw new Rejection(
                    RejectionCodes.SALES_ORDER_QUANTITY_BELOW_COMMITTED,
                    "A committed sales order line cannot be removed by an amendment.",
                    new Dictionary<string, string>
                    {
                        ["salesOrderLineId"] = existing.Id.ToString(),
                        ["committedQuantity"] = Format.QuantityValue(minimumQuantity),
                    });
            }

            removeExistingIds.Add(existing.Id);

            if (rowsByLine.TryGetValue(existing.Id, out var existingRows))
            {
                foreach (var row in existingRows)
                {
                    database.SalesOrderLineReservations.Remove(row);
                }
            }
        }

        var amendedTotal = Amounts.RoundMoney(targetOrder.Sum(id => targetById[id].LineAmount));
        var creditDecision = order.CreditDecision;
        var creditExposureValue = order.CreditExposure;
        var creditLimit = order.CreditLimit;
        var creditObservedAt = order.CreditObservedAt;
        var creditOverrideActorId = order.CreditOverrideActorId;
        var creditOverrideReason = order.CreditOverrideReason;

        if (order.Status != SalesOrderStatuses.Draft)
        {
            await SalesPartners.EnsureCustomerAsync(
                partners,
                customerCreditSettings,
                tenantId,
                order.CustomerId,
                order.LegalEntityId,
                cancellationToken);
            var exposure = await CreditCheck.RequireAsync(
                creditExposure,
                tenantId,
                order.CustomerId,
                order.LegalEntityId,
                cancellationToken);
            var observed = Amounts.RoundMoney(exposure.Exposure);
            var projected = Amounts.RoundMoney(observed - order.TotalAmount + amendedTotal);
            var blocked = exposure.CustomerInactive || projected > exposure.CreditLimit;
            creditExposureValue = observed;
            creditLimit = exposure.CreditLimit;
            creditObservedAt = now;

            if (blocked)
            {
                var canOverride = await scopeAuthorizer.Allows(SalesPermissions.CreditOverride, order.LegalEntityId, cancellationToken);

                if (!canOverride)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_CREDIT_BLOCKED,
                        exposure.CustomerInactive
                            ? "The customer profile is inactive for the legal entity."
                            : "The amended order would exceed the credit limit for the legal entity.",
                        new Dictionary<string, string>
                        {
                            ["exposure"] = projected.ToString("0.0000"),
                            ["creditLimit"] = exposure.CreditLimit.ToString("0.0000"),
                            ["customerInactive"] = exposure.CustomerInactive ? "true" : "false",
                        });
                }

                if (session.UserId == order.CreatedBy)
                {
                    throw new Rejection(
                        RejectionCodes.SALES_CREDIT_OVERRIDE_FORBIDDEN,
                        "The order creator cannot approve a credit limit override.",
                        new Dictionary<string, string>
                        {
                            ["overrideReason"] = "A different user must approve the override.",
                            ["createdBy"] = order.CreatedBy.ToString(),
                        });
                }

                var overrideText = Format.Text(body.CreditOverrideReason, "creditOverrideReason", 500, false);
                creditDecision = "blocked";
                creditOverrideActorId = session.UserId;
                creditOverrideReason = overrideText.Length == 0 ? reason : overrideText;
            }
            else
            {
                creditDecision = "approved";
                creditOverrideActorId = null;
                creditOverrideReason = null;
            }
        }

        var released = 0;

        foreach (var row in rowsToRelease.DistinctBy(x => x.Id))
        {
            await reservations.Release(row.ReservationId, cancellationToken);
            database.SalesOrderLineReservations.Remove(row);
            released++;
        }

        var reservationRowsAdded = new List<SalesOrderLineReservation>();

        if (reservePlans.Count > 0)
        {
            var expiryDays = (await inventorySettings.Get(tenantId, order.LegalEntityId, cancellationToken)).ReservationExpiryDays;
            var requests = reservePlans
                .Select(plan => new ReservationRequest(
                    $"sales-amend:{order.Id}:{order.Version + 1}:{plan.LineId}",
                    order.LegalEntityId,
                    plan.ItemId,
                    plan.WarehouseId,
                    plan.StorageLocationId,
                    plan.Quantity,
                    plan.Uom,
                    new DocumentReference("Sales", "sales_order", order.Id)
                    {
                        DocumentNumber = order.DocumentNumber,
                        Version = order.Version + 1,
                    },
                    now.AddDays(expiryDays),
                    plan.LotId,
                    plan.SerialId))
                .ToList();
            var outcomes = await reservations.ReserveMany(requests, cancellationToken);

            for (var index = 0; index < outcomes.Count; index++)
            {
                var reservation = outcomes[index].Reservation;

                if (reservation is null)
                {
                    continue;
                }

                var plan = reservePlans[index];
                var row = new SalesOrderLineReservation
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    SalesOrderLineId = plan.LineId,
                    ReservationId = reservation.ReservationId,
                    Quantity = Amounts.RoundQuantity(reservation.Quantity),
                    LotId = plan.LotId,
                    SerialId = plan.SerialId,
                    CreatedAt = now,
                };
                database.SalesOrderLineReservations.Add(row);
                reservationRowsAdded.Add(row);
                var line = targetById[plan.LineId];
                var reservedQuantity = Amounts.RoundQuantity(line.ReservedQuantity + reservation.Quantity);
                var fulfilledQuantity = Math.Max(line.DeliveredQuantity, line.InvoicedQuantity);
                targetById[plan.LineId] = line with
                {
                    ReservedQuantity = reservedQuantity,
                    ReservationId = line.ReservationId ?? reservation.ReservationId,
                    BackorderQuantity = Math.Max(
                        0,
                        Amounts.RoundQuantity(line.OrderedQuantity - reservedQuantity - fulfilledQuantity - line.CancelledQuantity)),
                };
            }
        }

        var finalLines = targetOrder.Select(id => targetById[id]).ToList();
        var total = amendedTotal;

        var nextStatus = order.Status;

        if (order.Status != SalesOrderStatuses.Draft)
        {
            var allCovered = finalLines.All(x =>
                x.ReservedQuantity + Math.Max(x.DeliveredQuantity, x.InvoicedQuantity) + x.CancelledQuantity
                >= x.OrderedQuantity);
            nextStatus = allCovered
                ? SalesOrderStatuses.Reserved
                : finalLines.Any(x => x.ReservedQuantity > 0)
                    ? SalesOrderStatuses.PartiallyReserved
                    : SalesOrderStatuses.Confirmed;
        }

        var updatedOrder = order with
        {
            Version = order.Version + 1,
            Status = nextStatus,
            Currency = entity.BaseCurrency,
            TotalAmount = total,
            CreditDecision = creditDecision,
            CreditExposure = creditExposureValue,
            CreditLimit = creditLimit,
            CreditObservedAt = creditObservedAt,
            CreditOverrideActorId = creditOverrideActorId,
            CreditOverrideReason = creditOverrideReason,
            UpdatedAt = now,
        };
        database.Entry(order).CurrentValues.SetValues(updatedOrder);

        foreach (var removedId in removeExistingIds)
        {
            var existing = reconciledById[removedId];
            var local = database.SalesOrderLines.Local.FirstOrDefault(x => x.Id == removedId);
            database.SalesOrderLines.Remove(local ?? existing);
        }

        foreach (var line in finalLines)
        {
            if (reconciledById.TryGetValue(line.Id, out var existing) && !removeExistingIds.Contains(line.Id))
            {
                SalesReservations.UpdateLine(database, line);
            }
            else
            {
                database.SalesOrderLines.Add(line);
            }
        }

        var amendmentId = Guid.NewGuid();
        var amendmentLineViews = finalLines.Select(line => new SalesOrderAmendmentLineView(
            line.Id,
            line.LineNumber,
            line.ItemId,
            line.Uom,
            line.RequiredDate,
            Format.Quantity(line.OrderedQuantity, line.Uom),
            Format.Quantity(line.ReservedQuantity, line.Uom),
            Format.Quantity(line.DeliveredQuantity, line.Uom),
            Format.Money(line.UnitPrice, line.Currency),
            line.PriceSource,
            line.PriceReferenceId,
            line.PriceListCode,
            line.PriceBreakMinimumQuantity is { } breakMinimum ? Format.Quantity(breakMinimum, line.Uom) : null,
            line.DiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
            line.AppliedMaxDiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
            line.DiscountOverrideActorId,
            line.DiscountOverrideReason,
            Format.Money(line.LineAmount, line.Currency),
            line.Currency)).ToList();
        var amendment = new SalesOrderAmendment
        {
            Id = amendmentId,
            TenantId = tenantId,
            SalesOrderId = order.Id,
            OrderVersion = updatedOrder.Version,
            PreviousOrderVersion = previousVersion,
            Status = updatedOrder.Status,
            PreviousStatus = previousStatus,
            Reason = reason,
            PreviousTotalAmount = previousTotalAmount,
            TotalAmount = total,
            Currency = entity.BaseCurrency,
            LinesJson = JsonSerializer.Serialize(amendmentLineViews, SalesRequest.JsonOptions),
            ActorUserId = session.UserId,
            CreatedAt = now,
        };
        database.SalesOrderAmendments.Add(amendment);
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = Operation,
            Key = idempotencyKey,
            ResourceId = amendmentId,
            RequestFingerprint = fingerprint,
            CreatedAt = now,
        });

        var eventId = Guid.NewGuid();
        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SalesOrderAmended",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    salesOrderId = order.Id,
                    order.DocumentNumber,
                    order.LegalEntityId,
                    order.CustomerId,
                    amendmentId,
                    previousVersion,
                    version = updatedOrder.Version,
                    previousStatus,
                    status = updatedOrder.Status,
                    reason,
                    previousTotalAmount,
                    totalAmount = total,
                    updatedOrder.Currency,
                    actorUserId = session.UserId,
                    releasedReservations = released,
                    reservedReservations = reservationRowsAdded.Count,
                    credit = new
                    {
                        decision = updatedOrder.CreditDecision,
                        exposure = updatedOrder.CreditExposure,
                        creditLimit = updatedOrder.CreditLimit,
                        overrideActorId = updatedOrder.CreditOverrideActorId,
                        overrideReason = updatedOrder.CreditOverrideReason,
                    },
                    lines = finalLines.Select(x => new
                    {
                        salesOrderLineId = x.Id,
                        x.ItemId,
                        x.WarehouseId,
                        x.StorageLocationId,
                        x.LotId,
                        x.SerialId,
                        orderedQuantity = x.OrderedQuantity,
                        reservedQuantity = x.ReservedQuantity,
                        x.Uom,
                        x.UnitPrice,
                        x.DiscountPercent,
                        x.LineAmount,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await auditTrail.Append(
            new AuditEntry(
                "amended",
                "SalesOrder",
                order.Id,
                order.LegalEntityId,
                new { status = previousStatus, version = previousVersion, totalAmount = previousTotalAmount },
                new
                {
                    amendmentId,
                    status = updatedOrder.Status,
                    updatedOrder.Version,
                    totalAmount = updatedOrder.TotalAmount,
                    reason,
                    released,
                    reserved = reservationRowsAdded.Count,
                }),
            cancellationToken);
        context.SetVersionHeader(updatedOrder.Version);
        return Results.Ok(SalesOrderQueries.View(updatedOrder, finalLines));
    }

    internal static async Task<IResult> List(
        Guid salesOrderId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var order = await SalesOrderQueries.FindAsync(database, tenantId, salesOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No sales order matches the identifier.");
        await scopeAuthorizer.Demand(SalesPermissions.Read, order.LegalEntityId, cancellationToken);
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.SalesOrderAmendments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SalesOrderId == salesOrderId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var views = rows.Select(View).ToList();
        return Results.Ok(new PageView<SalesOrderAmendmentView>(
            views,
            new PageMetaView(hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null, hasMore)));
    }

    private static SalesOrderAmendmentView View(SalesOrderAmendment amendment)
    {
        var lines = JsonSerializer.Deserialize<List<SalesOrderAmendmentLineView>>(
            amendment.LinesJson,
            SalesRequest.JsonOptions) ?? [];
        return new SalesOrderAmendmentView(
            amendment.Id,
            amendment.SalesOrderId,
            amendment.OrderVersion,
            amendment.PreviousOrderVersion,
            amendment.Status,
            amendment.PreviousStatus,
            amendment.Reason,
            Format.Money(amendment.PreviousTotalAmount, amendment.Currency),
            Format.Money(amendment.TotalAmount, amendment.Currency),
            amendment.Currency,
            amendment.ActorUserId,
            amendment.CreatedAt,
            lines);
    }
}
