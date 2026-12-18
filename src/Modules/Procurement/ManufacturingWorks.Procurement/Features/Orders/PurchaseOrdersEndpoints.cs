using ManufacturingWorks.Contracts;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseOrdersEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IBusinessPartnerDirectory partners,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CreatePurchaseOrderRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderManage, body.LegalEntityId, cancellationToken);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);
        var pricingDate = ProcurementFormat.BusinessDate(entity.TimeZone, now);

        var currency = (body.Currency ?? "").Trim().ToUpperInvariant();

        if (currency.Length != 3)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A three-letter currency code is required.",
                new Dictionary<string, string> { ["currency"] = "Required, ISO 4217." });
        }

        ProcurementFormat.EnsureBaseCurrency(currency, entity);

        if (body.SupplierId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SUPPLIER_REQUIRED,
                "A supplier is required.",
                new Dictionary<string, string> { ["supplierId"] = "Required." });
        }

        await ProcurementItems.EnsureSupplierAsync(partners, body.SupplierId, cancellationToken);

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase order requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var headerPromised = Format.EnsureDate(body.PromisedDate, "promisedDate");
        var itemIds = body.Lines.Select(x => x.ItemId).Distinct().ToArray();

        var source = await PurchaseOrderSourceResolver.ResolveAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.SupplierId,
            body.Source,
            itemIds,
            cancellationToken);

        var converter = uomConverter;
        var purchasable = await ProcurementItems.LoadPurchasableAsync(items, body.LegalEntityId, itemIds, cancellationToken);
        var prepared = new List<PreparedPurchaseOrderLine>(body.Lines.Count);

        foreach (var line in body.Lines)
        {
            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var (_, settings, baseQuantity) = await purchasable.EnsureAsync(
                converter,
                line.ItemId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            decimal unitPrice;
            string priceSource;
            Guid? priceReferenceId;

            if (line.UnitPrice is not null)
            {
                var parsed = ProcurementFormat.ParseMoney(line.UnitPrice, "lines.unitPrice");
                ProcurementFormat.EnsureCurrency(parsed.Amount, parsed.Currency, currency, "lines.unitPrice.currency");
                unitPrice = parsed.Amount;
                priceSource = ProcurementPriceSources.Manual;
                priceReferenceId = null;
            }
            else
            {
                var resolved = await ProcurementPricing.ResolvePurchaseAsync(
                    priceResolver,
                    new PriceQuery(
                        tenantId,
                        body.LegalEntityId,
                        body.SupplierId,
                        line.ItemId,
                        pricingDate,
                        baseQuantity.Uom),
                    cancellationToken);
                ProcurementFormat.EnsureCurrency(resolved.UnitPrice, resolved.CurrencyCode, currency, "lines.unitPrice.currency");
                unitPrice = resolved.UnitPrice;
                priceSource = resolved.Source;
                priceReferenceId = resolved.ReferenceId;
            }

            var taxCode = (string.IsNullOrWhiteSpace(line.TaxCode) ? settings.DefaultTaxCode : line.TaxCode)?.Trim() ?? "";

            if (taxCode.Length > 32)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A tax code may not exceed 32 characters.",
                    new Dictionary<string, string> { ["taxCode"] = "At most 32 characters." });
            }

            prepared.Add(new PreparedPurchaseOrderLine(
                line.ItemId,
                baseQuantity.Value,
                baseQuantity.Uom,
                taxCode,
                unitPrice,
                priceSource,
                priceReferenceId,
                line.PromisedDate ?? headerPromised));
        }

        var orderedTotal = Amounts.RoundMoney(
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
            Status = PurchaseOrderStatuses.Draft,
            LegalEntityId = body.LegalEntityId,
            SupplierId = body.SupplierId,
            Currency = currency,
            SourceType = source.Type,
            SourceDocumentId = source.DocumentId,
            SourceDocumentNumber = string.IsNullOrWhiteSpace(body.Source?.DocumentNumber)
                ? source.DocumentNumber
                : body.Source!.DocumentNumber!.Trim(),
            PaymentTermsCode = Format.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            PromisedDate = headerPromised,
            OrderedTotal = orderedTotal,
            ApprovalInstanceId = null,
            ApprovalInstanceNumber = 0,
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
            PriceSource = line.PriceSource,
            PriceReferenceId = line.PriceReferenceId,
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

        await auditTrail.Append(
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

        context.SetVersionHeader(order.Version);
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
        var limit = request.Limit();
        var cursor = request.Cursor();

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

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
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
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<PurchaseOrderView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid purchaseOrderId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        var order = await PurchaseOrderQueries.FindAsync(
            database,
            session.RequiredTenantId,
            purchaseOrderId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, order.LegalEntityId, cancellationToken);

        var lines = await PurchaseOrderQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            purchaseOrderId,
            cancellationToken);

        context.SetVersionHeader(order.Version);
        return Results.Ok(PurchaseOrderQueries.View(order, lines));
    }
}

internal sealed record PreparedPurchaseOrderLine(
    Guid ItemId,
    decimal Quantity,
    string Uom,
    string TaxCode,
    decimal UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    DateOnly PromisedDate);
