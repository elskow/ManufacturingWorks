using System.Globalization;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Procurement;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

public sealed class ProcurementMatching(
    ProcurementDbContext database,
    IItemCatalog items,
    IUomConverter uomConverter) : IProcurementMatching
{
    private sealed record InvoiceInput(
        Guid? SupplierInvoiceLineId,
        Guid ItemId,
        decimal BaseQuantity,
        decimal? BaseUnitPrice,
        string BaseUom);

    private sealed record ComputedLine(
        Guid? SupplierInvoiceLineId,
        Guid? PurchaseOrderLineId,
        Guid ItemId,
        string Uom,
        string Status,
        decimal OrderedQuantity,
        decimal ReceivedQuantity,
        decimal InvoicedQuantity,
        decimal InvoiceUnitPrice,
        decimal OrderUnitPrice,
        decimal QuantityVariance,
        decimal PriceVariance,
        decimal AmountVariance,
        bool WithinTolerance,
        string? OverrideReason,
        Guid? OverrideActorUserId,
        DateTimeOffset? OverriddenAt);

    private sealed class AllocationState
    {
        public decimal Quantity { get; set; }

        public decimal Amount { get; set; }

        public Guid? SupplierInvoiceLineId { get; set; }
    }

    public async Task<MatchResult> Evaluate(
        SupplierInvoiceMatchRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier invoice match request is required.",
                new Dictionary<string, string> { ["request"] = "Required." });
        }

        Format.EnsureIdentifier(request.TenantId, "tenantId");
        Format.EnsureIdentifier(request.SupplierInvoiceId, "supplierInvoiceId");
        Format.EnsureIdentifier(request.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(request.SupplierId, "supplierId");
        var invoiceNumber = Format.Text(
            request.SupplierInvoiceNumber,
            "supplierInvoiceNumber",
            64,
            true);
        var currency = Format.Text(request.Currency, "currency", 3, true).ToUpperInvariant();

        if (request.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A supplier invoice requires at least one line to match.",
                new Dictionary<string, string> { ["lines"] = "At least one line is required." });
        }

        var now = DateTimeOffset.UtcNow;

        GoodsReceipt? receipt = null;
        if (request.GoodsReceiptId is { } receiptId)
        {
            if (receiptId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A goods receipt identifier must not be empty.",
                    new Dictionary<string, string> { ["goodsReceiptId"] = "Omit or supply a non-empty identifier." });
            }

            receipt = await database.GoodsReceipts
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == request.TenantId && x.Id == receiptId,
                    cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No goods receipt matches the identifier.",
                    new Dictionary<string, string> { ["goodsReceiptId"] = receiptId.ToString() });

            if (receipt.LegalEntityId != request.LegalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_LEGAL_ENTITY_MISMATCH,
                    "The goods receipt belongs to another legal entity.",
                    new Dictionary<string, string> { ["goodsReceiptId"] = receipt.Id.ToString() });
            }
        }

        Guid? purchaseOrderId = request.PurchaseOrderId;
        if (purchaseOrderId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase order identifier must not be empty.",
                new Dictionary<string, string> { ["purchaseOrderId"] = "Omit or supply a non-empty identifier." });
        }

        if (receipt is not null)
        {
            if (purchaseOrderId is { } explicitOrderId && explicitOrderId != receipt.PurchaseOrderId)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "The goods receipt belongs to another purchase order.",
                    new Dictionary<string, string>
                    {
                        ["goodsReceiptId"] = receipt.Id.ToString(),
                        ["purchaseOrderId"] = explicitOrderId.ToString()
                    });
            }

            purchaseOrderId ??= receipt.PurchaseOrderId;
        }

        PurchaseOrder? order = null;
        IReadOnlyList<PurchaseOrderLine> orderLines = [];
        if (purchaseOrderId is { } orderId)
        {
            order = await PurchaseOrderQueries.FindAsync(
                database,
                request.TenantId,
                orderId,
                cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No purchase order matches the identifier.",
                    new Dictionary<string, string> { ["purchaseOrderId"] = orderId.ToString() });

            if (order.LegalEntityId != request.LegalEntityId)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_LEGAL_ENTITY_MISMATCH,
                    "The purchase order belongs to another legal entity.",
                    new Dictionary<string, string> { ["purchaseOrderId"] = order.Id.ToString() });
            }

            if (order.SupplierId != request.SupplierId)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_SUPPLIER_ORDER_MISMATCH,
                    "The purchase order belongs to another supplier.",
                    new Dictionary<string, string>
                    {
                        ["purchaseOrderId"] = order.Id.ToString(),
                        ["supplierId"] = order.SupplierId.ToString()
                    });
            }

            orderLines = await database.PurchaseOrderLines
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId && x.PurchaseOrderId == order.Id)
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);

            if (!string.Equals(order.Currency, currency, StringComparison.OrdinalIgnoreCase))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                    "The supplier invoice currency differs from the purchase order currency; matching compares amounts in one currency.",
                    new Dictionary<string, string> { ["currency"] = order.Currency });
            }
        }

        Dictionary<Guid, decimal>? receiptAcceptedByOrderLine = null;
        if (receipt is not null)
        {
            if (!string.Equals(receipt.Status, GoodsReceiptStatuses.Posted, StringComparison.Ordinal))
            {
                throw new Rejection(
                    ProcurementRejections.ReceiptNotPosted,
                    "A supplier invoice match references a goods receipt that is not posted.",
                    new Dictionary<string, string>
                    {
                        ["goodsReceiptId"] = receipt.Id.ToString(),
                        ["status"] = receipt.Status
                    });
            }

            var receiptLines = await database.GoodsReceiptLines
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId && x.GoodsReceiptId == receipt.Id)
                .ToListAsync(cancellationToken);
            var orderLineIds = orderLines.Select(x => x.Id).ToHashSet();

            if (receiptLines.Any(x => !orderLineIds.Contains(x.PurchaseOrderLineId)))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A goods receipt line belongs to another purchase order.",
                    new Dictionary<string, string>
                    {
                        ["goodsReceiptId"] = receipt.Id.ToString(),
                        ["purchaseOrderId"] = receipt.PurchaseOrderId.ToString()
                    });
            }

            receiptAcceptedByOrderLine = receiptLines
                .GroupBy(x => x.PurchaseOrderLineId)
                .ToDictionary(
                    group => group.Key,
                    group => Amounts.RoundQuantity(
                        group.Sum(line => Math.Max(0m, line.Quantity - line.RejectedQuantity))));
        }

        var distinctItems = request.Lines.Select(x => x.ItemId).Distinct().ToArray();
        foreach (var itemId in distinctItems)
        {
            Format.EnsureIdentifier(itemId, "itemId");
        }

        var snapshots = distinctItems.Length == 0
            ? new Dictionary<Guid, ItemSnapshot>()
            : (await items.GetMany(request.TenantId, distinctItems, cancellationToken)).ToDictionary(x => x.ItemId);

        var invoiceInputs = new List<InvoiceInput>(request.Lines.Count);
        var orderUomByItem = orderLines
            .GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => x.First().Uom);

        foreach (var line in request.Lines)
        {
            var quantity = Amounts.RoundQuantity(line.Quantity);
            if (quantity <= 0)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                    "A supplier invoice match line requires a positive quantity.",
                    new Dictionary<string, string> { ["quantity"] = line.Quantity.ToString(CultureInfo.InvariantCulture) });
            }

            var item = snapshots.GetValueOrDefault(line.ItemId);
            var requestedUom = string.IsNullOrWhiteSpace(line.Uom) ? null : line.Uom.Trim();
            if (requestedUom is not null && item is null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No item matches a supplier invoice line.",
                    new Dictionary<string, string> { ["itemId"] = line.ItemId.ToString() });
            }

            var baseQuantity = item is null
                ? quantity
                : Amounts.RoundQuantity(await QuantityConversion.ToBaseAsync(
                    request.TenantId,
                    uomConverter,
                    item,
                    quantity,
                    requestedUom,
                    RejectionCodes.PROCUREMENT_UOM_MISMATCH,
                    cancellationToken));

            if (baseQuantity <= 0)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                    "A supplier invoice match line converts to a positive base quantity.",
                    new Dictionary<string, string> { ["quantity"] = baseQuantity.ToString(CultureInfo.InvariantCulture) });
            }

            decimal? baseUnitPrice = null;
            if (line.UnitPrice is { } suppliedPrice)
            {
                if (suppliedPrice < 0)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "A supplier invoice unit price must not be negative.",
                        new Dictionary<string, string> { ["unitPrice"] = suppliedPrice.ToString(CultureInfo.InvariantCulture) });
                }

                baseUnitPrice = Amounts.RoundMoney(suppliedPrice * quantity / baseQuantity);
            }

            var baseUom = item?.BaseUom
                ?? (orderUomByItem.TryGetValue(line.ItemId, out var orderUom) ? orderUom : requestedUom ?? "EA");
            invoiceInputs.Add(new InvoiceInput(
                line.SupplierInvoiceLineId,
                line.ItemId,
                baseQuantity,
                baseUnitPrice,
                baseUom));
        }

        var settings = await database.ProcurementSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == request.TenantId && x.LegalEntityId == request.LegalEntityId,
                cancellationToken);

        var priceTolerance = settings is null ? 0m : Amounts.RoundMoney(settings.PriceTolerance);
        var quantityTolerance = settings is null ? 0m : Amounts.RoundQuantity(settings.QuantityTolerance);

        var existingMatch = await database.SupplierInvoiceMatches
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == request.TenantId && x.SupplierInvoiceId == request.SupplierInvoiceId,
                cancellationToken);
        var existingLines = existingMatch is null
            ? []
            : await database.SupplierInvoiceMatchLines
                .AsNoTracking()
                .Where(x => x.TenantId == request.TenantId && x.SupplierInvoiceMatchId == existingMatch.Id)
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);
        var existingByOrderLine = existingLines
            .Where(x => x.PurchaseOrderLineId is not null)
            .GroupBy(x => x.PurchaseOrderLineId!.Value)
            .ToDictionary(x => x.Key, x => x.OrderByDescending(l => l.LineNumber).First());
        var existingUnmatched = existingLines
            .Where(x => x.PurchaseOrderLineId is null)
            .GroupBy(x => (x.ItemId, x.SupplierInvoiceLineId))
            .ToDictionary(x => x.Key, x => x.OrderByDescending(l => l.LineNumber).First());

        var capacity = orderLines.ToDictionary(
            x => x.Id,
            x => Amounts.RoundQuantity(Math.Max(0m, x.OrderedQuantity - x.InvoicedQuantity)));
        var allocations = orderLines.ToDictionary(x => x.Id, _ => new AllocationState());
        var unmatched = new List<(InvoiceInput Input, decimal Quantity, decimal UnitPrice)>();

        foreach (var input in invoiceInputs)
        {
            var remaining = input.BaseQuantity;
            var item = snapshots.GetValueOrDefault(input.ItemId);
            var itemOrderLines = orderLines
                .Where(x => x.ItemId == input.ItemId)
                .OrderBy(x => x.LineNumber)
                .ToList();

            foreach (var orderLine in itemOrderLines)
            {
                if (remaining <= 0)
                {
                    break;
                }

                var available = capacity[orderLine.Id];
                if (available <= 0)
                {
                    continue;
                }

                decimal applied;
                decimal appliedBase;

                if (item is null)
                {
                    applied = Amounts.RoundQuantity(Math.Min(available, remaining));
                    appliedBase = applied;
                }
                else
                {
                    var availableBase = await ProcurementItems.BaseQuantityAsync(
                        uomConverter,
                        request.TenantId,
                        item,
                        available,
                        orderLine.Uom,
                        cancellationToken);

                    if (availableBase <= 0)
                    {
                        continue;
                    }

                    appliedBase = Amounts.RoundQuantity(Math.Min(availableBase, remaining));
                    if (appliedBase <= 0)
                    {
                        continue;
                    }

                    applied = await ProcurementItems.FromBaseAsync(
                        uomConverter,
                        request.TenantId,
                        item,
                        appliedBase,
                        orderLine.Uom,
                        cancellationToken);

                    if (applied > available)
                    {
                        applied = available;
                        appliedBase = await ProcurementItems.BaseQuantityAsync(
                            uomConverter,
                            request.TenantId,
                            item,
                            applied,
                            orderLine.Uom,
                            cancellationToken);
                    }

                    if (applied <= 0)
                    {
                        continue;
                    }

                    appliedBase = await ProcurementItems.BaseQuantityAsync(
                        uomConverter,
                        request.TenantId,
                        item,
                        applied,
                        orderLine.Uom,
                        cancellationToken);
                }

                if (applied <= 0)
                {
                    continue;
                }

                var price = input.BaseUnitPrice is { } basePrice
                    ? ProcurementFormat.ConvertedUnitPrice(appliedBase, applied, basePrice)
                    : Amounts.RoundMoney(orderLine.UnitPrice);
                var state = allocations[orderLine.Id];
                state.Quantity = Amounts.RoundQuantity(state.Quantity + applied);
                state.Amount += applied * price;
                state.SupplierInvoiceLineId ??= input.SupplierInvoiceLineId;
                capacity[orderLine.Id] = Amounts.RoundQuantity(available - applied);
                remaining = Amounts.RoundQuantity(remaining - appliedBase);
            }

            if (remaining > 0)
            {
                if (order is not null && itemOrderLines.Count > 0)
                {
                    throw new Rejection(
                        RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                        "The invoiced quantity exceeds the ordered quantity remaining on the purchase order.",
                        new Dictionary<string, string>
                        {
                            ["purchaseOrderId"] = order.Id.ToString(),
                            ["itemId"] = input.ItemId.ToString(),
                            ["remaining"] = remaining.ToString("0.000000", CultureInfo.InvariantCulture)
                        });
                }

                var fallbackPrice = input.BaseUnitPrice ?? 0m;
                unmatched.Add((input, remaining, fallbackPrice));
            }
        }

        var computed = new List<ComputedLine>();

        foreach (var line in orderLines)
        {
            var state = allocations[line.Id];
            if (state.Quantity <= 0)
            {
                continue;
            }

            var ordered = Amounts.RoundQuantity(line.OrderedQuantity);
            var received = receiptAcceptedByOrderLine is null
                ? Amounts.RoundQuantity(line.ReceivedQuantity)
                : Amounts.RoundQuantity(receiptAcceptedByOrderLine.GetValueOrDefault(line.Id));
            var invoiced = Amounts.RoundQuantity(line.InvoicedQuantity + state.Quantity);
            var invoiceUnitPrice = Amounts.RoundMoney(state.Amount / state.Quantity);
            var orderUnitPrice = Amounts.RoundMoney(line.UnitPrice);
            var quantityVariance = Amounts.RoundQuantity(invoiced - received);
            var priceVariance = Amounts.RoundMoney(invoiceUnitPrice - orderUnitPrice);
            var amountVariance = Amounts.RoundMoney(quantityVariance * orderUnitPrice + priceVariance * state.Quantity);
            var withinTolerance = Math.Abs(quantityVariance) <= quantityTolerance
                && Math.Abs(priceVariance) <= priceTolerance;
            var existing = existingByOrderLine.GetValueOrDefault(line.Id);
            var lineOverrideReason = !string.IsNullOrWhiteSpace(existing?.OverrideReason)
                ? existing!.OverrideReason
                : null;
            Guid? lineOverrideActor = lineOverrideReason is null ? null : existing?.OverrideActorUserId;
            DateTimeOffset? lineOverriddenAt = lineOverrideReason is null ? null : existing?.OverriddenAt;
            var status = lineOverrideReason is not null || withinTolerance
                ? "passed"
                : "exception";

            computed.Add(new ComputedLine(
                state.SupplierInvoiceLineId,
                line.Id,
                line.ItemId,
                line.Uom,
                status,
                ordered,
                received,
                invoiced,
                invoiceUnitPrice,
                orderUnitPrice,
                quantityVariance,
                priceVariance,
                amountVariance,
                withinTolerance,
                lineOverrideReason,
                lineOverrideActor,
                lineOverriddenAt));
        }

        foreach (var (input, quantity, unitPrice) in unmatched)
        {
            var quantityVariance = Amounts.RoundQuantity(quantity);
            var priceVariance = Amounts.RoundMoney(unitPrice);
            var amountVariance = Amounts.RoundMoney(quantityVariance * priceVariance);
            var existing = existingUnmatched.GetValueOrDefault((input.ItemId, input.SupplierInvoiceLineId));
            var lineOverrideReason = !string.IsNullOrWhiteSpace(existing?.OverrideReason)
                ? existing!.OverrideReason
                : null;
            Guid? lineOverrideActor = lineOverrideReason is null ? null : existing?.OverrideActorUserId;
            DateTimeOffset? lineOverriddenAt = lineOverrideReason is null ? null : existing?.OverriddenAt;

            computed.Add(new ComputedLine(
                input.SupplierInvoiceLineId,
                null,
                input.ItemId,
                input.BaseUom,
                lineOverrideReason is not null ? "passed" : "exception",
                0m,
                0m,
                quantityVariance,
                priceVariance,
                0m,
                quantityVariance,
                priceVariance,
                amountVariance,
                false,
                lineOverrideReason,
                lineOverrideActor,
                lineOverriddenAt));
        }

        var resultStatus = computed.Any(x => x.Status == "exception")
            ? "exception"
            : computed.Any(x => x.QuantityVariance != 0m || x.PriceVariance != 0m || x.AmountVariance != 0m)
                ? "passed"
                : "matched";

        var matchId = existingMatch?.Id ?? Guid.NewGuid();
        var match = new SupplierInvoiceMatch
        {
            Id = matchId,
            TenantId = request.TenantId,
            SupplierInvoiceId = request.SupplierInvoiceId,
            SupplierInvoiceNumber = invoiceNumber,
            LegalEntityId = request.LegalEntityId,
            PurchaseOrderId = order?.Id ?? purchaseOrderId,
            GoodsReceiptId = receipt?.Id ?? request.GoodsReceiptId,
            Currency = currency,
            Status = resultStatus,
            ComparedAt = now,
            Version = (existingMatch?.Version ?? 0) + 1
        };

        var matchLines = computed
            .Select((line, index) => new SupplierInvoiceMatchLine
            {
                Id = Guid.NewGuid(),
                TenantId = request.TenantId,
                SupplierInvoiceMatchId = matchId,
                LineNumber = index + 1,
                SupplierInvoiceLineId = line.SupplierInvoiceLineId,
                PurchaseOrderLineId = line.PurchaseOrderLineId,
                ItemId = line.ItemId,
                Uom = line.Uom,
                Status = line.Status,
                OrderedQuantity = line.OrderedQuantity,
                ReceivedQuantity = line.ReceivedQuantity,
                InvoicedQuantity = line.InvoicedQuantity,
                InvoiceUnitPrice = line.InvoiceUnitPrice,
                OrderUnitPrice = line.OrderUnitPrice,
                QuantityVariance = line.QuantityVariance,
                PriceVariance = line.PriceVariance,
                AmountVariance = line.AmountVariance,
                WithinTolerance = line.WithinTolerance,
                OverrideReason = line.OverrideReason,
                OverrideActorUserId = line.OverrideActorUserId,
                OverriddenAt = line.OverriddenAt
            })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var trackedMatch = existingMatch is null
            ? null
            : await database.SupplierInvoiceMatches
                .FirstOrDefaultAsync(
                    x => x.TenantId == request.TenantId && x.Id == existingMatch.Id,
                    cancellationToken);
        if (trackedMatch is null)
        {
            database.SupplierInvoiceMatches.Add(match);
        }
        else
        {
            database.Entry(trackedMatch).CurrentValues.SetValues(match);
            var previousLines = await database.SupplierInvoiceMatchLines
                .Where(x => x.TenantId == request.TenantId && x.SupplierInvoiceMatchId == matchId)
                .ToListAsync(cancellationToken);
            database.SupplierInvoiceMatchLines.RemoveRange(previousLines);
        }

        database.SupplierInvoiceMatchLines.AddRange(matchLines);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The supplier invoice match was updated by another request.",
                new Dictionary<string, string> { ["supplierInvoiceId"] = request.SupplierInvoiceId.ToString() });
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The supplier invoice match was updated by another request.",
                new Dictionary<string, string> { ["supplierInvoiceId"] = request.SupplierInvoiceId.ToString() });
        }

        return ToContract(match, matchLines);
    }

    public async Task<MatchResult> ClearExceptions(
        Guid tenantId,
        Guid supplierInvoiceId,
        IReadOnlyList<MatchExceptionClearLine> lines,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        if (lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "At least one match line must be cleared.",
                new Dictionary<string, string> { ["lines"] = "At least one line is required." });
        }

        var reasons = new Dictionary<Guid, string>();

        foreach (var line in lines)
        {
            Format.EnsureIdentifier(line.LineId, "lineId");

            if (reasons.ContainsKey(line.LineId))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A match line may be cleared only once per request.",
                    new Dictionary<string, string> { ["lineId"] = line.LineId.ToString() });
            }

            var reason = Format.Text(
                line.Reason,
                "reason",
                500,
                true,
                ProcurementRejections.MatchOverrideReasonRequired);
            reasons[line.LineId] = reason;
        }

        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var match = await database.SupplierInvoiceMatches
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.SupplierInvoiceId == supplierInvoiceId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No supplier invoice match matches the identifier.",
                new Dictionary<string, string> { ["supplierInvoiceId"] = supplierInvoiceId.ToString() });

        var matchLines = await database.SupplierInvoiceMatchLines
            .Where(x => x.TenantId == tenantId && x.SupplierInvoiceMatchId == match.Id)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
        var byId = matchLines.ToDictionary(x => x.Id);
        var updatedLines = new Dictionary<Guid, SupplierInvoiceMatchLine>();

        foreach (var (lineId, reason) in reasons)
        {
            if (!byId.TryGetValue(lineId, out var matchLine))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No supplier invoice match line matches the identifier.",
                    new Dictionary<string, string> { ["lineId"] = lineId.ToString() });
            }

            if (!string.Equals(matchLine.Status, "exception", StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Only open exception match lines can be cleared.",
                    new Dictionary<string, string> { ["lineId"] = lineId.ToString() });
            }

            var cleared = matchLine with
            {
                Status = "passed",
                OverrideReason = reason,
                OverrideActorUserId = actorUserId,
                OverriddenAt = now
            };
            database.Entry(matchLine).CurrentValues.SetValues(cleared);
            updatedLines[lineId] = cleared;
        }

        var finalLines = matchLines
            .Select(line => updatedLines.GetValueOrDefault(line.Id, line))
            .ToList();
        var hasOpenException = finalLines.Any(x => string.Equals(x.Status, "exception", StringComparison.Ordinal));
        var hasVariance = finalLines.Any(x => x.QuantityVariance != 0m || x.PriceVariance != 0m || x.AmountVariance != 0m);
        var status = hasOpenException
            ? "exception"
            : hasVariance
                ? "passed"
                : "matched";
        var updatedMatch = match with
        {
            Status = status,
            Version = match.Version + 1
        };
        database.Entry(match).CurrentValues.SetValues(updatedMatch);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The supplier invoice match was updated by another request.",
                new Dictionary<string, string> { ["supplierInvoiceId"] = supplierInvoiceId.ToString() });
        }

        return ToContract(updatedMatch, finalLines);
    }

    public async Task<MatchResult?> GetMatchResult(
        Guid tenantId,
        Guid supplierInvoiceId,
        CancellationToken cancellationToken)
    {
        var match = await database.SupplierInvoiceMatches
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.SupplierInvoiceId == supplierInvoiceId,
                cancellationToken);

        if (match is null)
        {
            return null;
        }

        var lines = await database.SupplierInvoiceMatchLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierInvoiceMatchId == match.Id)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

        return ToContract(match, lines);
    }

    private static MatchResult ToContract(
        SupplierInvoiceMatch match,
        IReadOnlyList<SupplierInvoiceMatchLine> lines) =>
        new(
            match.Id,
            match.SupplierInvoiceId,
            match.SupplierInvoiceNumber,
            match.LegalEntityId,
            match.PurchaseOrderId,
            match.GoodsReceiptId,
            match.Currency,
            match.Status,
            match.ComparedAt,
            lines
                .OrderBy(x => x.LineNumber)
                .Select(line => new MatchLineResult(
                    line.Id,
                    line.SupplierInvoiceLineId,
                    line.PurchaseOrderLineId,
                    line.ItemId,
                    line.Uom,
                    line.Status,
                    line.OrderedQuantity,
                    line.ReceivedQuantity,
                    line.InvoicedQuantity,
                    line.InvoiceUnitPrice,
                    line.OrderUnitPrice,
                    line.QuantityVariance,
                    new Money(line.PriceVariance, match.Currency),
                    new Money(line.AmountVariance, match.Currency),
                    line.WithinTolerance,
                    line.OverrideReason,
                    line.OverrideActorUserId,
                    line.OverriddenAt))
                .ToList());
}
