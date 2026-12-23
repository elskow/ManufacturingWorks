using ManufacturingWorks.Contracts;
using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Accounting;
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
        ITaxCodeDirectory taxCodes,
        IBusinessPartnerDirectory partners,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CreatePurchaseOrderRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var idempotencyKey = ProcurementRequest.OptionalIdempotencyKey(request);
        var fingerprint = idempotencyKey is null ? "" : ProcurementRequest.RequestFingerprint(body);

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderManage, body.LegalEntityId, cancellationToken);

        if (idempotencyKey is not null)
        {
            var replay = await ProcurementRequest.FindIdempotencyAsync(
                database,
                tenantId,
                "purchase_order",
                idempotencyKey,
                fingerprint,
                cancellationToken);

            if (replay is not null)
            {
                var replayView = await PurchaseOrderQueries.ViewAsync(database, tenantId, replay.ResourceId, cancellationToken);
                context.SetVersionHeader(replayView.Version);
                return Results.Ok(replayView);
            }
        }

        var prepared = await PrepareAsync(
            tenantId,
            null,
            body,
            database,
            items,
            priceResolver,
            taxCodes,
            partners,
            legalEntities,
            uomConverter,
            now,
            cancellationToken);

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
            CounterpartLegalEntityId = body.CounterpartLegalEntityId,
            IntercompanySalesOrderId = body.IntercompanySalesOrderId,
            Currency = prepared.Currency,
            SourceType = prepared.Source.Type,
            SourceDocumentId = prepared.Source.DocumentId,
            SourceDocumentNumber = prepared.SourceDocumentNumber,
            PaymentTermsCode = prepared.PaymentTermsCode,
            PromisedDate = prepared.PromisedDate,
            OrderedTotal = prepared.OrderedTotal,
            ApprovalInstanceId = null,
            ApprovalInstanceNumber = 0,
            IssuedAt = null,
            ClosedAt = null,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedBy = session.UserId,
        };

        var lines = BuildLines(tenantId, orderId, prepared.Lines);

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

        if (idempotencyKey is not null)
        {
            ProcurementRequest.AddIdempotencyKey(
                database,
                tenantId,
                "purchase_order",
                idempotencyKey,
                fingerprint,
                order.Id,
                now);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            if (idempotencyKey is not null)
            {
                var existing = await database.IdempotencyKeys
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Operation == "purchase_order" && x.Key == idempotencyKey,
                        cancellationToken);

                if (existing is not null)
                {
                    ProcurementRequest.EnsureIdempotencyFingerprint(existing, fingerprint);
                    var replayView = await PurchaseOrderQueries.ViewAsync(database, tenantId, existing.ResourceId, cancellationToken);
                    context.SetVersionHeader(replayView.Version);
                    return Results.Ok(replayView);
                }
            }

            throw;
        }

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

    internal static async Task<IResult> Revise(
        Guid purchaseOrderId,
        CreatePurchaseOrderRequest body,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IPriceResolver priceResolver,
        ITaxCodeDirectory taxCodes,
        IBusinessPartnerDirectory partners,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase order body is required.",
                new Dictionary<string, string> { ["body"] = "Required." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderManage, order.LegalEntityId, cancellationToken);
        request.RequireVersion(order.Version);

        if (body.LegalEntityId != order.LegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase order cannot move to another legal entity.",
                new Dictionary<string, string> { ["legalEntityId"] = order.LegalEntityId.ToString() });
        }

        if (order.Status is not (PurchaseOrderStatuses.Draft or PurchaseOrderStatuses.Rejected))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
                $"A purchase order in {order.Status} cannot be revised.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        if (order.Status == PurchaseOrderStatuses.Rejected)
        {
            PurchaseOrderLifecycle.EnsureTransition(order.Status, PurchaseOrderStatuses.Draft);
        }

        var prepared = await PrepareAsync(
            tenantId,
            order.Id,
            body,
            database,
            items,
            priceResolver,
            taxCodes,
            partners,
            legalEntities,
            uomConverter,
            now,
            cancellationToken);

        var existingLines = await PurchaseOrderQueries.LockLinesAsync(database, tenantId, order.Id, cancellationToken);
        database.PurchaseOrderLines.RemoveRange(existingLines);
        var lines = BuildLines(tenantId, order.Id, prepared.Lines);
        database.PurchaseOrderLines.AddRange(lines);

        var updated = order with
        {
            Version = order.Version + 1,
            Status = PurchaseOrderStatuses.Draft,
            SupplierId = body.SupplierId,
            CounterpartLegalEntityId = body.CounterpartLegalEntityId,
            IntercompanySalesOrderId = body.IntercompanySalesOrderId,
            Currency = prepared.Currency,
            SourceType = prepared.Source.Type,
            SourceDocumentId = prepared.Source.DocumentId,
            SourceDocumentNumber = prepared.SourceDocumentNumber,
            PaymentTermsCode = prepared.PaymentTermsCode,
            PromisedDate = prepared.PromisedDate,
            OrderedTotal = prepared.OrderedTotal,
            ApprovalInstanceId = null,
            ApprovalInstanceNumber = 0,
            RejectionReason = null,
            CloseReason = null,
            IssuedAt = null,
            ClosedAt = null,
            UpdatedAt = now,
        };
        database.Entry(order).CurrentValues.SetValues(updated);

        database.ApprovalActions.Add(new ApprovalAction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = order.LegalEntityId,
            EntityType = "PurchaseOrder",
            EntityId = order.Id,
            EntityVersion = updated.Version,
            Action = "revised",
            ActorUserId = session.UserId,
            ApprovalInstanceId = null,
            CreatedAt = now,
        });

        database.PurchaseOrderVersions.Add(new PurchaseOrderVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PurchaseOrderId = order.Id,
            Version = updated.Version,
            Status = updated.Status,
            Reason = "revised",
            LinesJson = PurchaseOrderQueries.Snapshot(lines),
            ActorUserId = session.UserId,
            CreatedAt = now,
        });

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "revised",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new
                {
                    status = order.Status,
                    version = order.Version,
                    order.SupplierId,
                    order.Currency,
                    order.PromisedDate,
                    order.OrderedTotal,
                    order.ApprovalInstanceId,
                    order.ApprovalInstanceNumber,
                    order.RejectionReason,
                    lineCount = existingLines.Count,
                },
                new
                {
                    updated.Status,
                    updated.Version,
                    updated.SupplierId,
                    updated.Currency,
                    updated.PromisedDate,
                    updated.OrderedTotal,
                    updated.ApprovalInstanceId,
                    updated.ApprovalInstanceNumber,
                    updated.RejectionReason,
                    lineCount = lines.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(await PurchaseOrderQueries.ViewAsync(database, tenantId, order.Id, cancellationToken));
    }

    private static async Task<PreparedPurchaseOrder> PrepareAsync(
        Guid tenantId,
        Guid? excludeOrderId,
        CreatePurchaseOrderRequest body,
        ProcurementDbContext database,
        IItemCatalog items,
        IPriceResolver priceResolver,
        ITaxCodeDirectory taxCodes,
        IBusinessPartnerDirectory partners,
        ILegalEntityDirectory legalEntities,
        IUomConverter converter,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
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

        if (body.SupplierId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SUPPLIER_REQUIRED,
                "A supplier is required.",
                new Dictionary<string, string> { ["supplierId"] = "Required." });
        }

        var supplier = await ProcurementItems.EnsureSupplierAsync(partners, tenantId, body.SupplierId, cancellationToken);

        ProcurementItems.EnsureIntercompanyPair(
            body.CounterpartLegalEntityId,
            body.IntercompanySalesOrderId,
            "intercompanySalesOrderId");

        if (body.CounterpartLegalEntityId is { } counterpartEntityId)
        {
            ProcurementItems.EnsureIntercompanyLink(supplier, counterpartEntityId, body.LegalEntityId);
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A purchase order requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var headerPromised = Format.EnsureDate(body.PromisedDate, "promisedDate");
        var itemIds = body.Lines.Select(x => x.ItemId).Distinct().ToArray();

        var purchasable = await ProcurementItems.LoadPurchasableAsync(items, tenantId, body.LegalEntityId, itemIds, cancellationToken);
        var resolvedLines = new List<(CreatePurchaseOrderLinePayload Line, ItemSnapshot Item, ItemCompanySettings Settings, SerialQuantity BaseQuantity)>(body.Lines.Count);

        foreach (var line in body.Lines)
        {
            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var (item, settings, baseQuantity) = await purchasable.EnsureAsync(
                converter,
                line.ItemId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);
            resolvedLines.Add((line, item, settings, baseQuantity));
        }

        var source = await PurchaseOrderSourceResolver.ResolveAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.SupplierId,
            body.Source,
            resolvedLines.Select(x => (x.Line.ItemId, x.BaseQuantity.Value)).ToList(),
            resolvedLines.GroupBy(x => x.Line.ItemId).ToDictionary(x => x.Key, x => x.First().Item.BaseUom),
            converter,
            excludeOrderId,
            cancellationToken);

        var prepared = new List<PreparedPurchaseOrderLine>(body.Lines.Count);

        foreach (var (line, item, settings, baseQuantity) in resolvedLines)
        {
            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var purchasingUom = string.IsNullOrWhiteSpace(settings.PurchasingUomCode)
                ? item.BaseUom
                : settings.PurchasingUomCode.Trim();
            var lineQuantity = await ProcurementItems.FromBaseAsync(
                converter,
                tenantId,
                item,
                baseQuantity.Value,
                purchasingUom,
                cancellationToken);

            if (lineQuantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                    "The ordered quantity is too small after conversion to the purchasing unit of measure.",
                    new Dictionary<string, string>
                    {
                        ["itemId"] = line.ItemId.ToString(),
                        ["uom"] = purchasingUom,
                    });
            }

            decimal unitPrice;
            string priceSource;
            Guid? priceReferenceId;

            if (line.UnitPrice is not null)
            {
                var parsed = ProcurementFormat.ParseMoney(line.UnitPrice, "lines.unitPrice");
                ProcurementFormat.EnsureCurrency(parsed.Amount, parsed.Currency, currency, "lines.unitPrice.currency");
                unitPrice = ProcurementFormat.ConvertedUnitPrice(quantity.Value, lineQuantity, parsed.Amount);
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
                unitPrice = ProcurementFormat.ConvertedUnitPrice(baseQuantity.Value, lineQuantity, resolved.UnitPrice);
                priceSource = resolved.Source;
                priceReferenceId = resolved.ReferenceId;
            }

            var defaultTaxCode = string.IsNullOrWhiteSpace(settings.PurchasingTaxCode)
                ? settings.DefaultTaxCode
                : settings.PurchasingTaxCode;
            var taxCode = (string.IsNullOrWhiteSpace(line.TaxCode)
                ? defaultTaxCode
                : line.TaxCode)?.Trim() ?? "";

            if (taxCode.Length > 32)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A tax code may not exceed 32 characters.",
                    new Dictionary<string, string> { ["taxCode"] = "At most 32 characters." });
            }

            if (taxCode.Length == 0)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_TAX_CODE_NOT_FOUND,
                    "No tax code resolves for this line from the request or the item company settings.",
                    new Dictionary<string, string>
                    {
                        ["itemId"] = line.ItemId.ToString(),
                        ["legalEntityId"] = body.LegalEntityId.ToString(),
                        ["taxCode"] = "Required from the line or the item company settings purchasing/default tax code.",
                    });
            }

            var taxCodeSnapshot = await taxCodes.Find(tenantId, body.LegalEntityId, taxCode, cancellationToken);

            if (taxCodeSnapshot is null || !taxCodeSnapshot.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_TAX_CODE_NOT_FOUND,
                    "No active tax code matches the selected tax code for this legal entity.",
                    new Dictionary<string, string>
                    {
                        ["taxCode"] = taxCode,
                        ["legalEntityId"] = body.LegalEntityId.ToString(),
                    });
            }

            var linePromisedDate = line.PromisedDate is { } suppliedPromisedDate
                ? Format.EnsureDate(suppliedPromisedDate, "lines.promisedDate")
                : headerPromised;

            prepared.Add(new PreparedPurchaseOrderLine(
                line.ItemId,
                lineQuantity,
                purchasingUom,
                taxCode,
                unitPrice,
                priceSource,
                priceReferenceId,
                linePromisedDate));
        }

        var orderedTotal = Amounts.RoundMoney(
            prepared.Sum(x => x.Quantity * x.UnitPrice));
        var sourceDocumentNumber = string.IsNullOrWhiteSpace(body.Source?.DocumentNumber)
            ? source.DocumentNumber
            : body.Source!.DocumentNumber!.Trim();

        return new PreparedPurchaseOrder(
            currency,
            Format.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            headerPromised,
            orderedTotal,
            source,
            sourceDocumentNumber,
            prepared);
    }

    private static List<PurchaseOrderLine> BuildLines(
        Guid tenantId,
        Guid orderId,
        IReadOnlyList<PreparedPurchaseOrderLine> lines) =>
        lines.Select((line, index) => new PurchaseOrderLine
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

    private sealed record PreparedPurchaseOrder(
        string Currency,
        string PaymentTermsCode,
        DateOnly PromisedDate,
        decimal OrderedTotal,
        ResolvedPurchaseOrderSource Source,
        string? SourceDocumentNumber,
        List<PreparedPurchaseOrderLine> Lines);

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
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
            await scopeAuthorizer.Demand(ProcurementPermissions.Read, entity, cancellationToken);
            query = query.Where(x => x.LegalEntityId == entity);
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

    internal static async Task<IResult> LinkSalesOrder(
        Guid purchaseOrderId,
        LinkIntercompanySalesOrderRequest body,
        ProcurementDbContext database,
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

        if (body is null || body.SalesOrderId is not { } salesOrderId || salesOrderId == Guid.Empty
            || body.CounterpartLegalEntityId is not { } counterpartEntityId || counterpartEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An intercompany link names the sales order and its legal entity.",
                new Dictionary<string, string>
                {
                    ["salesOrderId"] = "Required.",
                    ["counterpartLegalEntityId"] = "Required.",
                });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var order = await PurchaseOrderQueries.LockAsync(database, tenantId, purchaseOrderId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase order matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.OrderManage, order.LegalEntityId, cancellationToken);

        request.RequireVersion(order.Version);

        if (order.Status is PurchaseOrderStatuses.Cancelled or PurchaseOrderStatuses.Rejected or PurchaseOrderStatuses.Closed)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A cancelled, rejected, or closed purchase order cannot be linked.",
                new Dictionary<string, string> { ["status"] = order.Status });
        }

        if (order.IntercompanySalesOrderId is { } existing
            && (existing != salesOrderId || order.CounterpartLegalEntityId != counterpartEntityId))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The purchase order is already linked to another sales order.",
                new Dictionary<string, string> { ["salesOrderId"] = existing.ToString() });
        }

        var supplier = await ProcurementItems.EnsureSupplierAsync(partners, tenantId, order.SupplierId, cancellationToken);
        ProcurementItems.EnsureIntercompanyLink(supplier, counterpartEntityId, order.LegalEntityId);

        var updated = order with
        {
            IntercompanySalesOrderId = salesOrderId,
            CounterpartLegalEntityId = counterpartEntityId,
            Version = order.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(order).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "intercompany.linked",
                "PurchaseOrder",
                order.Id,
                order.LegalEntityId,
                new { order.IntercompanySalesOrderId, order.CounterpartLegalEntityId },
                new { updated.IntercompanySalesOrderId, updated.CounterpartLegalEntityId }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        context.SetVersionHeader(updated.Version);
        var lines = await PurchaseOrderQueries.LinesAsync(database, tenantId, purchaseOrderId, cancellationToken);
        return Results.Ok(PurchaseOrderQueries.View(updated, lines));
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

    internal static async Task<IResult> GetVersions(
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

        var versions = await database.PurchaseOrderVersions
            .AsNoTracking()
            .Where(x => x.TenantId == session.RequiredTenantId && x.PurchaseOrderId == order.Id)
            .OrderBy(x => x.Version)
            .ToListAsync(cancellationToken);

        context.SetVersionHeader(order.Version);
        return Results.Ok(PurchaseOrderQueries.VersionHistory(order, versions));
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
