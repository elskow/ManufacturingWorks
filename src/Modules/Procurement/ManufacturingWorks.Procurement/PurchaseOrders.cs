using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseOrderQueries
{
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    internal static decimal Remaining(PurchaseOrderLine line) =>
        ProcurementFormat.RoundQuantity(
            line.OrderedQuantity - line.ReceivedQuantity - line.CancelledQuantity - line.WaivedQuantity);

    internal static Task<PurchaseOrder?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken) =>
        database.PurchaseOrders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == purchaseOrderId,
                cancellationToken);

    internal static async Task<PurchaseOrder?> LockAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.purchase_orders
            WHERE tenant_id = {tenantId} AND id = {purchaseOrderId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.PurchaseOrders
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == purchaseOrderId,
                cancellationToken);
    }

    internal static Task<List<PurchaseOrderLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken) =>
        database.PurchaseOrderLines
            .Where(x => x.TenantId == tenantId && x.PurchaseOrderId == purchaseOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<List<PurchaseOrderLine>> LockLinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.purchase_order_lines
            WHERE tenant_id = {tenantId} AND purchase_order_id = {purchaseOrderId}
            ORDER BY line_number
            FOR UPDATE
            """,
            cancellationToken);

        return await database.PurchaseOrderLines
            .Where(x => x.TenantId == tenantId && x.PurchaseOrderId == purchaseOrderId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);
    }

    internal static string Snapshot(IEnumerable<PurchaseOrderLine> lines) =>
        JsonSerializer.Serialize(
            lines
                .OrderBy(x => x.LineNumber)
                .Select(x => new
                {
                    lineId = x.Id,
                    lineNumber = x.LineNumber,
                    x.ItemId,
                    x.Uom,
                    x.TaxCode,
                    orderedQuantity = x.OrderedQuantity,
                    receivedQuantity = x.ReceivedQuantity,
                    invoicedQuantity = x.InvoicedQuantity,
                    cancelledQuantity = x.CancelledQuantity,
                    waivedQuantity = x.WaivedQuantity,
                    x.UnitPrice,
                    x.PriceSource,
                    x.PromisedDate,
                }),
            SnapshotOptions);

    internal static PurchaseOrderView View(PurchaseOrder order, IEnumerable<PurchaseOrderLine> lines) => new(
        order.Id,
        order.Version,
        order.DocumentNumber,
        order.Status,
        order.LegalEntityId,
        order.SupplierId,
        order.Currency,
        new PurchaseOrderSourceView(order.SourceType, order.SourceDocumentId, order.SourceDocumentNumber),
        order.PaymentTermsCode,
        order.PromisedDate,
        ProcurementFormat.Money(order.OrderedTotal, order.Currency),
        order.ApprovalInstanceId,
        order.IssuedAt,
        order.ClosedAt,
        order.CreatedAt,
        order.UpdatedAt,
        lines.OrderBy(x => x.LineNumber).Select(line => LineView(line, order.Currency)).ToList());

    private static PurchaseOrderLineView LineView(PurchaseOrderLine line, string orderCurrency) => new(
        line.Id,
        line.LineNumber,
        line.ItemId,
        line.Uom,
        line.TaxCode,
        ProcurementFormat.Quantity(line.OrderedQuantity, line.Uom),
        ProcurementFormat.Quantity(line.ReceivedQuantity, line.Uom),
        ProcurementFormat.Quantity(line.InvoicedQuantity, line.Uom),
        ProcurementFormat.Quantity(line.CancelledQuantity, line.Uom),
        ProcurementFormat.Quantity(line.WaivedQuantity, line.Uom),
        ProcurementFormat.Quantity(Remaining(line), line.Uom),
        ProcurementFormat.Money(line.UnitPrice, orderCurrency),
        line.PriceSource,
        line.PromisedDate);

    internal static async Task<PurchaseOrderView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid purchaseOrderId,
        CancellationToken cancellationToken)
    {
        var order = await FindAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        var lines = await LinesAsync(database, tenantId, purchaseOrderId, cancellationToken);
        return View(order, lines);
    }
}

internal sealed record ResolvedPurchaseOrderSource(
    string Type,
    Guid DocumentId,
    string? DocumentNumber,
    IReadOnlyDictionary<Guid, (decimal UnitPrice, string Currency)> QuotationPrices);

internal static class PurchaseOrderSourceResolver
{
    internal static async Task<ResolvedPurchaseOrderSource> ResolveAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid supplierId,
        PurchaseOrderSourcePayload? source,
        Guid[] itemIds,
        CancellationToken cancellationToken)
    {
        if (source is null || source.DocumentId == Guid.Empty)
        {
            throw new Rejection(
                "PROCUREMENT_SOURCE_REQUIRED",
                "A purchase order requires an approved purchase requisition or an approved supplier quotation.",
                new Dictionary<string, string> { ["source"] = "Required." });
        }

        var type = source.Type?.Trim() ?? "";

        if (string.Equals(type, ProcurementSources.PurchaseRequisition, StringComparison.Ordinal))
        {
            return await ResolveRequisitionAsync(database, tenantId, legalEntityId, source, itemIds, cancellationToken);
        }

        if (string.Equals(type, ProcurementSources.SupplierQuotation, StringComparison.Ordinal))
        {
            return await ResolveQuotationAsync(database, tenantId, legalEntityId, supplierId, source, itemIds, cancellationToken);
        }

        throw new Rejection(
            "PROCUREMENT_SOURCE_REQUIRED",
            "The source type must be purchase_requisition or supplier_quotation.",
            new Dictionary<string, string> { ["source.type"] = "Unsupported." });
    }

    private static async Task<ResolvedPurchaseOrderSource> ResolveRequisitionAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        PurchaseOrderSourcePayload source,
        Guid[] itemIds,
        CancellationToken cancellationToken)
    {
        var requisition = await database.PurchaseRequisitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == source.DocumentId,
                cancellationToken)
            ?? throw new Rejection(
                "PROCUREMENT_SOURCE_REQUIRED",
                "The purchase requisition does not exist.",
                new Dictionary<string, string> { ["source.documentId"] = "Not found." });

        if (requisition.LegalEntityId != legalEntityId
            || !string.Equals(requisition.Status, PurchaseRequisitionStatuses.Approved, StringComparison.Ordinal))
        {
            throw new Rejection(
                "PROCUREMENT_SOURCE_REQUIRED",
                "The purchase requisition is not approved for this legal entity.",
                new Dictionary<string, string> { ["source.documentId"] = requisition.Status });
        }

        var lineItems = await database.PurchaseRequisitionLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseRequisitionId == requisition.Id)
            .Select(x => x.ItemId)
            .ToListAsync(cancellationToken);

        var covered = lineItems.ToHashSet();

        foreach (var itemId in itemIds)
        {
            if (!covered.Contains(itemId))
            {
                throw new Rejection(
                    "PROCUREMENT_SOURCE_REQUIRED",
                    "The item is not on the approved purchase requisition.",
                    new Dictionary<string, string> { ["source.documentId"] = itemId.ToString() });
            }
        }

        return new ResolvedPurchaseOrderSource(
            ProcurementSources.PurchaseRequisition,
            requisition.Id,
            requisition.DocumentNumber,
            new Dictionary<Guid, (decimal, string)>());
    }

    private static async Task<ResolvedPurchaseOrderSource> ResolveQuotationAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid supplierId,
        PurchaseOrderSourcePayload source,
        Guid[] itemIds,
        CancellationToken cancellationToken)
    {
        var quotation = await database.SupplierQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == source.DocumentId,
                cancellationToken)
            ?? throw new Rejection(
                "PROCUREMENT_SOURCE_REQUIRED",
                "The supplier quotation does not exist.",
                new Dictionary<string, string> { ["source.documentId"] = "Not found." });

        if (quotation.SupplierId != supplierId
            || !string.Equals(quotation.Status, "received", StringComparison.Ordinal))
        {
            throw new Rejection(
                "PROCUREMENT_SOURCE_REQUIRED",
                "The supplier quotation does not belong to this supplier or is not received.",
                new Dictionary<string, string> { ["source.documentId"] = quotation.Status });
        }

        var rfq = await database.Rfqs
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == quotation.RfqId,
                cancellationToken)
            ?? throw new Rejection("PROCUREMENT_SOURCE_REQUIRED", "The quotation RFQ no longer exists.");

        if (rfq.LegalEntityId != legalEntityId)
        {
            throw new Rejection(
                "PROCUREMENT_SOURCE_REQUIRED",
                "The quotation belongs to another legal entity.",
                new Dictionary<string, string> { ["source.documentId"] = rfq.Id.ToString() });
        }

        var rfqLines = await database.RfqLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfq.Id)
            .ToListAsync(cancellationToken);

        var rfqLineItems = rfqLines.ToDictionary(x => x.Id, x => x.ItemId);

        var quotationLines = await database.SupplierQuotationLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierQuotationId == quotation.Id)
            .ToListAsync(cancellationToken);

        var prices = new Dictionary<Guid, (decimal UnitPrice, string Currency)>();

        foreach (var line in quotationLines)
        {
            if (rfqLineItems.TryGetValue(line.RfqLineId, out var itemId) && !prices.ContainsKey(itemId))
            {
                prices[itemId] = (line.UnitPrice, line.Currency);
            }
        }

        foreach (var itemId in itemIds)
        {
            if (!prices.ContainsKey(itemId))
            {
                throw new Rejection(
                    "PROCUREMENT_PRICE_NOT_FOUND",
                    "The supplier quotation carries no line for this item.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }
        }

        return new ResolvedPurchaseOrderSource(
            ProcurementSources.SupplierQuotation,
            quotation.Id,
            rfq.DocumentNumber,
            prices);
    }
}

internal static class PurchaseOrdersEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IItemCatalog items,
        IBusinessPartnerDirectory partners,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CreatePurchaseOrderRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        var currency = (body.Currency ?? "").Trim().ToUpperInvariant();

        if (currency.Length != 3)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A three-letter currency code is required.",
                new Dictionary<string, string> { ["currency"] = "Required, ISO 4217." });
        }

        ProcurementFormat.EnsureBaseCurrency(currency, entity);

        if (body.SupplierId == Guid.Empty)
        {
            throw new Rejection(
                "PROCUREMENT_SUPPLIER_REQUIRED",
                "A supplier is required.",
                new Dictionary<string, string> { ["supplierId"] = "Required." });
        }

        await ProcurementItems.EnsureSupplierAsync(partners, body.SupplierId, cancellationToken);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A purchase order requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var headerPromised = ProcurementFormat.EnsureDate(body.PromisedDate, "promisedDate");
        var itemIds = body.Lines.Select(x => x.ItemId).Distinct().ToArray();

        var source = await PurchaseOrderSourceResolver.ResolveAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.SupplierId,
            body.Source,
            itemIds,
            cancellationToken);

        var converter = services.GetService<IUomConverter>();
        var prepared = new List<PreparedPurchaseOrderLine>(body.Lines.Count);

        foreach (var line in body.Lines)
        {
            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var (item, settings, baseQuantity) = await ProcurementItems.EnsurePurchasableAsync(
                items,
                converter,
                line.ItemId,
                body.LegalEntityId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            (decimal UnitPrice, string Currency) price;

            if (line.UnitPrice is not null)
            {
                price = ProcurementFormat.ParseMoney(line.UnitPrice, "lines.unitPrice");
                ProcurementFormat.EnsureCurrency(price.UnitPrice, price.Currency, currency, "lines.unitPrice.currency");
            }
            else if (source.QuotationPrices.TryGetValue(line.ItemId, out var quoted))
            {
                ProcurementFormat.EnsureCurrency(quoted.UnitPrice, quoted.Currency, currency, "lines.unitPrice.currency");
                price = quoted;
            }
            else
            {
                throw new Rejection(
                    "PROCUREMENT_PRICE_NOT_FOUND",
                    $"No supplier price or item default price resolves for item {item.Code}.",
                    new Dictionary<string, string> { ["itemId"] = line.ItemId.ToString() });
            }

            var taxCode = (string.IsNullOrWhiteSpace(line.TaxCode) ? settings.DefaultTaxCode : line.TaxCode)?.Trim() ?? "";

            if (taxCode.Length > 32)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A tax code may not exceed 32 characters.",
                    new Dictionary<string, string> { ["taxCode"] = "At most 32 characters." });
            }

            prepared.Add(new PreparedPurchaseOrderLine(
                line.ItemId,
                baseQuantity.Value,
                baseQuantity.Uom,
                taxCode,
                price.UnitPrice,
                line.PromisedDate ?? headerPromised));
        }

        var orderedTotal = ProcurementFormat.RoundMoney(
            prepared.Sum(x => x.Quantity * x.UnitPrice));

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Procurement", "purchase_order", body.LegalEntityId),
            cancellationToken);

        var orderId = Guid.NewGuid();
        var order = new PurchaseOrder
        {
            Id = orderId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            Status = PurchaseOrderStatuses.Submitted,
            LegalEntityId = body.LegalEntityId,
            SupplierId = body.SupplierId,
            Currency = currency,
            SourceType = source.Type,
            SourceDocumentId = source.DocumentId,
            SourceDocumentNumber = string.IsNullOrWhiteSpace(body.Source?.DocumentNumber)
                ? source.DocumentNumber
                : body.Source!.DocumentNumber!.Trim(),
            PaymentTermsCode = ProcurementFormat.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            PromisedDate = headerPromised,
            OrderedTotal = orderedTotal,
            ApprovalInstanceId = null,
            IssuedAt = null,
            ClosedAt = null,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedBy = session.UserId,
        };

        var lines = prepared.Select((line, index) => new PurchaseOrderLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PurchaseOrderId = orderId,
            LineNumber = index + 1,
            ItemId = line.ItemId,
            Uom = line.Uom,
            TaxCode = line.TaxCode,
            OrderedQuantity = line.Quantity,
            ReceivedQuantity = 0,
            InvoicedQuantity = 0,
            CancelledQuantity = 0,
            WaivedQuantity = 0,
            UnitPrice = line.UnitPrice,
            PriceSource = "supplier",
            PromisedDate = line.PromisedDate,
        }).ToList();

        var version = new PurchaseOrderVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PurchaseOrderId = orderId,
            Version = 1,
            Status = order.Status,
            Reason = null,
            LinesJson = PurchaseOrderQueries.Snapshot(lines),
            ActorUserId = session.UserId,
            CreatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.PurchaseOrders.Add(order);
        database.PurchaseOrderLines.AddRange(lines);
        database.PurchaseOrderVersions.Add(version);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "created",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                null,
                new
                {
                    order.DocumentNumber,
                    order.SupplierId,
                    order.Currency,
                    order.SourceType,
                    order.SourceDocumentId,
                    lineCount = lines.Count,
                    order.OrderedTotal,
                }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{order.Version}\"";
        var view = PurchaseOrderQueries.View(order, lines);
        return Results.Created($"/api/v1/purchase-orders/{order.Id}", view);
    }

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? supplierId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = ProcurementRequest.Limit(request);
        var cursor = ProcurementRequest.Cursor(request);

        var query = database.PurchaseOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (supplierId is { } supplier)
        {
            query = query.Where(x => x.SupplierId == supplier);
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

        var (rows, hasMore) = await ProcurementPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.PurchaseOrderLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.PurchaseOrderId))
                .ToListAsync(cancellationToken);

        var byOrder = lineRows.GroupBy(x => x.PurchaseOrderId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(order => PurchaseOrderQueries.View(
                order,
                byOrder.GetValueOrDefault(order.Id, [])))
            .ToList();

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? ProcurementRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<PurchaseOrderView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);

        var order = await PurchaseOrderQueries.FindAsync(
            database,
            session.RequiredTenantId,
            purchaseOrderId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No purchase order matches the identifier.");

        var lines = await PurchaseOrderQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            purchaseOrderId,
            cancellationToken);

        context.Response.Headers.ETag = $"\"{order.Version}\"";
        return Results.Ok(PurchaseOrderQueries.View(order, lines));
    }
}

internal sealed record PreparedPurchaseOrderLine(
    Guid ItemId,
    decimal Quantity,
    string Uom,
    string TaxCode,
    decimal UnitPrice,
    DateOnly PromisedDate);
