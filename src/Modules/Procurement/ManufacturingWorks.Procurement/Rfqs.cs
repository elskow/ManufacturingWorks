using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Procurement;

internal static class RfqQueries
{
    internal static Task<Rfq?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid rfqId,
        CancellationToken cancellationToken) =>
        database.Rfqs
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == rfqId, cancellationToken);

    internal static async Task<Rfq?> LockAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid rfqId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.rfqs
            WHERE tenant_id = {tenantId} AND id = {rfqId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Rfqs
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == rfqId, cancellationToken);
    }

    internal static Task<List<RfqLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid rfqId,
        CancellationToken cancellationToken) =>
        database.RfqLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfqId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static async Task<RfqView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid rfqId,
        CancellationToken cancellationToken)
    {
        var rfq = await FindAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No RFQ matches the identifier.");

        var lines = await LinesAsync(database, tenantId, rfqId, cancellationToken);
        var quotations = await database.SupplierQuotations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfqId)
            .ToListAsync(cancellationToken);

        var quotationIds = quotations.Select(x => x.Id).ToList();

        var quotationLines = quotationIds.Count == 0
            ? []
            : await database.SupplierQuotationLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && quotationIds.Contains(x.SupplierQuotationId))
                .ToListAsync(cancellationToken);

        var quotationById = quotations.ToDictionary(x => x.Id);

        var views = quotationLines
            .Where(x => quotationById.ContainsKey(x.SupplierQuotationId))
            .Select(line =>
            {
                var quotation = quotationById[line.SupplierQuotationId];
                return new SupplierQuotationView(
                    line.Id,
                    quotation.Id,
                    quotation.RfqId,
                    line.RfqLineId,
                    quotation.SupplierId,
                    ProcurementFormat.Money(line.UnitPrice, line.Currency),
                    line.Uom,
                    line.DeliveryDate,
                    line.PaymentTermsCode,
                    quotation.Status,
                    quotation.ReceivedAt);
            })
            .OrderBy(x => x.SupplierId)
            .ThenBy(x => x.RfqLineId)
            .ToList();

        return new RfqView(
            rfq.Id,
            rfq.Version,
            rfq.DocumentNumber,
            rfq.LegalEntityId,
            rfq.Status,
            rfq.ResponseDeadline,
            rfq.InvitedSupplierIds,
            rfq.CreatedAt,
            rfq.UpdatedAt,
            lines
                .Select(line => new RfqLineView(
                    line.Id,
                    line.LineNumber,
                    line.ItemId,
                    ProcurementFormat.Quantity(line.Quantity, line.Uom),
                    line.PurchaseRequisitionLineId))
                .ToList(),
            views);
    }
}

internal static class RfqsEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IItemCatalog items,
        IBusinessPartnerDirectory partners,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CreateRfqRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.RequisitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        var deadline = body.ResponseDeadline.ToUniversalTime();

        if (deadline <= now)
        {
            throw new Rejection(
                "PROCUREMENT_RFQ_DEADLINE_INVALID",
                "A response deadline must lie in the future.",
                new Dictionary<string, string> { ["responseDeadline"] = "Must be in the future." });
        }

        var invited = (body.InvitedSupplierIds ?? []).Distinct().ToArray();

        if (invited.Length == 0)
        {
            throw new Rejection(
                "PROCUREMENT_RFQ_SUPPLIER_REQUIRED",
                "An RFQ requires at least one invited supplier.",
                new Dictionary<string, string> { ["invitedSupplierIds"] = "At least one supplier." });
        }

        foreach (var supplierId in invited)
        {
            await ProcurementItems.EnsureSupplierAsync(partners, supplierId, cancellationToken);
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "An RFQ requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var converter = services.GetService<IUomConverter>();
        var prepared = new List<RfqLine>(body.Lines.Count);
        var lineNumber = 1;

        foreach (var line in body.Lines)
        {
            var requisitionLine = await database.PurchaseRequisitionLines
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == line.PurchaseRequisitionLineId,
                    cancellationToken)
                ?? throw new Rejection(
                    "PROCUREMENT_SOURCE_REQUIRED",
                    "The purchase requisition line does not exist.",
                    new Dictionary<string, string> { ["purchaseRequisitionLineId"] = line.PurchaseRequisitionLineId.ToString() });

            var requisition = await database.PurchaseRequisitions
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == requisitionLine.PurchaseRequisitionId,
                    cancellationToken)
                ?? throw new Rejection("PROCUREMENT_SOURCE_REQUIRED", "The purchase requisition no longer exists.");

            if (requisition.LegalEntityId != body.LegalEntityId
                || !string.Equals(requisition.Status, PurchaseRequisitionStatuses.Approved, StringComparison.Ordinal)
                || requisitionLine.ItemId != line.ItemId)
            {
                throw new Rejection(
                    "PROCUREMENT_SOURCE_REQUIRED",
                    "The RFQ line does not come from an approved requisition line of this legal entity.",
                    new Dictionary<string, string> { ["purchaseRequisitionLineId"] = line.PurchaseRequisitionLineId.ToString() });
            }

            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var (_, _, baseQuantity) = await ProcurementItems.EnsurePurchasableAsync(
                items,
                converter,
                line.ItemId,
                body.LegalEntityId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            prepared.Add(new RfqLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RfqId = Guid.Empty,
                LineNumber = lineNumber++,
                ItemId = line.ItemId,
                Quantity = baseQuantity.Value,
                Uom = baseQuantity.Uom,
                PurchaseRequisitionLineId = requisitionLine.Id,
            });
        }

        var rfqId = Guid.NewGuid();
        var year = ProcurementFormat.BusinessYear(entity.TimeZone, now);
        var rfq = new Rfq
        {
            Id = rfqId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = $"RFQ-{year:D4}-{rfqId.ToString("N")[..8].ToUpperInvariant()}",
            LegalEntityId = body.LegalEntityId,
            Status = RfqStatuses.Issued,
            ResponseDeadline = deadline,
            InvitedSupplierIds = invited,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var lines = prepared
            .Select(line => line with { RfqId = rfqId })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.Rfqs.Add(rfq);
        database.RfqLines.AddRange(lines);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "issued",
                "Rfq",
                rfq.Id,
                rfq.LegalEntityId,
                null,
                new
                {
                    rfq.DocumentNumber,
                    rfq.ResponseDeadline,
                    invitedSupplierIds = invited,
                    lineCount = lines.Count,
                }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{rfq.Version}\"";
        return Results.Created(
            $"/api/v1/rfqs/{rfq.Id}",
            await RfqQueries.ViewAsync(database, tenantId, rfq.Id, cancellationToken));
    }

    internal static async Task<IResult> RecordQuotation(
        Guid rfqId,
        RecordSupplierQuotationRequest body,
        ProcurementDbContext database,
        IBusinessPartnerDirectory partners,
        IServiceProvider services,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.RequisitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var price = ProcurementFormat.ParseMoney(body.UnitPrice, "unitPrice");
        var uom = ProcurementFormat.Text(body.Uom, "uom", 16, true);

        if (body.DeliveryDate == default)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A delivery date is required.",
                new Dictionary<string, string> { ["deliveryDate"] = "Required." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var rfq = await RfqQueries.LockAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No RFQ matches the identifier.");

        if (!string.Equals(rfq.Status, RfqStatuses.Issued, StringComparison.Ordinal) || now > rfq.ResponseDeadline)
        {
            throw new Rejection(
                "PROCUREMENT_RFQ_CLOSED",
                "The RFQ is closed against further quotations.",
                new Dictionary<string, string> { ["rfqId"] = rfqId.ToString() });
        }

        if (!rfq.InvitedSupplierIds.Contains(body.SupplierId))
        {
            throw new Rejection(
                "PROCUREMENT_SUPPLIER_NOT_INVITED",
                "The supplier was not invited to this RFQ.",
                new Dictionary<string, string> { ["supplierId"] = body.SupplierId.ToString() });
        }

        await ProcurementItems.EnsureSupplierAsync(partners, body.SupplierId, cancellationToken);

        var rfqLine = await database.RfqLines
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.RfqId == rfq.Id && x.Id == body.RfqLineId,
                cancellationToken)
            ?? throw new Rejection(
                "PLATFORM_RESOURCE_NOT_FOUND",
                "No RFQ line matches the identifier.",
                new Dictionary<string, string> { ["rfqLineId"] = body.RfqLineId.ToString() });

        if (!string.Equals(uom, rfqLine.Uom, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                "PROCUREMENT_UOM_MISMATCH",
                $"The quotation is expressed in {uom} but the RFQ line is in {rfqLine.Uom}.",
                new Dictionary<string, string> { ["uom"] = rfqLine.Uom });
        }

        var quotation = await database.SupplierQuotations
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.RfqId == rfq.Id && x.SupplierId == body.SupplierId,
                cancellationToken);

        if (quotation is null)
        {
            quotation = new SupplierQuotation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RfqId = rfq.Id,
                SupplierId = body.SupplierId,
                Status = "received",
                ReceivedAt = now,
            };

            database.SupplierQuotations.Add(quotation);
        }

        var line = await database.SupplierQuotationLines
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.SupplierQuotationId == quotation.Id
                    && x.RfqLineId == rfqLine.Id,
                cancellationToken);

        if (line is null)
        {
            line = new SupplierQuotationLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                SupplierQuotationId = quotation.Id,
                RfqLineId = rfqLine.Id,
                UnitPrice = price.Amount,
                Currency = price.Currency,
                Uom = uom,
                DeliveryDate = body.DeliveryDate,
                PaymentTermsCode = ProcurementFormat.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            };

            database.SupplierQuotationLines.Add(line);
        }
        else
        {
            database.Entry(line).CurrentValues.SetValues(line with
            {
                UnitPrice = price.Amount,
                Currency = price.Currency,
                DeliveryDate = body.DeliveryDate,
                PaymentTermsCode = ProcurementFormat.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            });
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ProcurementAudit.AppendAsync(
            services,
            new AuditEntry(
                "quotation_recorded",
                "Rfq",
                rfq.Id,
                rfq.LegalEntityId,
                null,
                new
                {
                    supplierId = body.SupplierId,
                    rfqLineId = rfqLine.Id,
                    price = price.Amount,
                    currency = price.Currency,
                    uom,
                    body.DeliveryDate,
                }),
            cancellationToken);

        return Results.Created(
            $"/api/v1/rfqs/{rfq.Id}/quotations/{line.Id}",
            new SupplierQuotationView(
                line.Id,
                quotation.Id,
                rfq.Id,
                line.RfqLineId,
                quotation.SupplierId,
                ProcurementFormat.Money(line.UnitPrice, line.Currency),
                line.Uom,
                line.DeliveryDate,
                line.PaymentTermsCode,
                quotation.Status,
                quotation.ReceivedAt));
    }

    internal static async Task<IResult> Comparison(
        Guid rfqId,
        ProcurementDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var rfq = await RfqQueries.FindAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No RFQ matches the identifier.");

        var entity = await legalEntities.Get(rfq.LegalEntityId, cancellationToken);
        var lines = await RfqQueries.LinesAsync(database, tenantId, rfq.Id, cancellationToken);

        var quotations = await database.SupplierQuotations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfq.Id)
            .ToListAsync(cancellationToken);

        var quotationIds = quotations.Select(x => x.Id).ToList();

        var quotationLines = quotationIds.Count == 0
            ? []
            : await database.SupplierQuotationLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && quotationIds.Contains(x.SupplierQuotationId))
                .ToListAsync(cancellationToken);

        var quotationById = quotations.ToDictionary(x => x.Id);
        var result = new List<QuotationComparisonLineView>(lines.Count);

        foreach (var line in lines)
        {
            var candidates = quotationLines
                .Where(x => x.RfqLineId == line.Id && quotationById.ContainsKey(x.SupplierQuotationId))
                .Select(x => new
                {
                    Quotation = quotationById[x.SupplierQuotationId],
                    Line = x,
                    Eligible = string.Equals(x.Currency, entity.BaseCurrency, StringComparison.OrdinalIgnoreCase),
                })
                .ToList();

            var ranked = candidates
                .Where(x => x.Eligible)
                .OrderBy(x => x.Line.UnitPrice)
                .ThenBy(x => x.Line.DeliveryDate)
                .ThenBy(x => x.Quotation.SupplierId)
                .Select((x, index) => new QuotationRankingView(
                    x.Quotation.Id,
                    x.Quotation.SupplierId,
                    ProcurementFormat.Money(x.Line.UnitPrice, x.Line.Currency),
                    x.Line.Uom,
                    x.Line.DeliveryDate,
                    x.Line.PaymentTermsCode,
                    index + 1,
                    true,
                    null))
                .ToList();

            ranked.AddRange(candidates
                .Where(x => !x.Eligible)
                .OrderBy(x => x.Quotation.SupplierId)
                .Select(x => new QuotationRankingView(
                    x.Quotation.Id,
                    x.Quotation.SupplierId,
                    ProcurementFormat.Money(x.Line.UnitPrice, x.Line.Currency),
                    x.Line.Uom,
                    x.Line.DeliveryDate,
                    x.Line.PaymentTermsCode,
                    null,
                    false,
                    "ACCOUNTING_CURRENCY_UNSUPPORTED")));

            result.Add(new QuotationComparisonLineView(
                line.Id,
                line.ItemId,
                ProcurementFormat.Quantity(line.Quantity, line.Uom),
                ranked));
        }

        return Results.Ok(new QuotationComparisonView(rfq.Id, DateTimeOffset.UtcNow, result));
    }

    internal static async Task<IResult> List(
        ProcurementDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = ProcurementRequest.Limit(request);
        var cursor = ProcurementRequest.Cursor(request);

        var query = database.Rfqs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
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

        var views = new List<RfqView>(rows.Count);

        foreach (var rfq in rows)
        {
            views.Add(await RfqQueries.ViewAsync(database, tenantId, rfq.Id, cancellationToken));
        }

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? ProcurementRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<RfqView>(views, page));
    }

    internal static async Task<IResult> Close(
        Guid rfqId,
        ProcurementDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(ProcurementPermissions.RequisitionManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var rfq = await RfqQueries.LockAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No RFQ matches the identifier.");

        ProcurementRequest.RequireVersion(request, rfq.Version);

        if (string.Equals(rfq.Status, RfqStatuses.Issued, StringComparison.Ordinal))
        {
            var updated = rfq with
            {
                Version = rfq.Version + 1,
                Status = RfqStatuses.Closed,
                UpdatedAt = now,
            };

            database.Entry(rfq).CurrentValues.SetValues(updated);

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            await ProcurementAudit.AppendAsync(
                services,
                new AuditEntry(
                    "closed",
                    "Rfq",
                    rfq.Id,
                    rfq.LegalEntityId,
                    new { status = rfq.Status },
                    new { status = updated.Status }),
                cancellationToken);
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken);
        }

        var current = await RfqQueries.FindAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No RFQ matches the identifier.");

        context.Response.Headers.ETag = $"\"{current.Version}\"";
        return Results.Ok(await RfqQueries.ViewAsync(database, tenantId, rfqId, cancellationToken));
    }
}
