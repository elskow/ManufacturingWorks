using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Sales;

internal static class QuotationQueries
{
    internal static Task<Quotation?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken) =>
        database.Quotations
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == quotationId,
                cancellationToken);

    internal static async Task<Quotation> LockAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM sales.quotations
            WHERE tenant_id = {tenantId} AND id = {quotationId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Quotations
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == quotationId,
                cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No quotation matches the identifier.");
    }

    internal static Task<List<QuotationLine>> LinesAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken) =>
        database.QuotationLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.QuotationId == quotationId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static QuotationView View(Quotation quotation, IEnumerable<QuotationLine> lines) => new(
        quotation.Id,
        quotation.DocumentNumber,
        quotation.LegalEntityId,
        quotation.CustomerId,
        quotation.Status,
        quotation.QuotationDate,
        quotation.RequestedDeliveryDate,
        quotation.ValidityEndDate,
        quotation.Currency,
        SalesFormat.Money(quotation.TotalAmount, quotation.Currency),
        quotation.AcceptedAt,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new QuotationLineView(
                line.Id,
                line.LineNumber,
                line.ItemId,
                SalesFormat.Quantity(line.Quantity, line.Uom),
                line.Uom,
                SalesFormat.Money(line.UnitPrice, line.Currency),
                line.PriceSource,
                line.DiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.AppliedMaxDiscountPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                line.Currency,
                SalesFormat.Money(line.LineAmount, line.Currency)))
            .ToList(),
        quotation.Version);

    internal static async Task<QuotationView> ViewAsync(
        SalesDbContext database,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken)
    {
        var quotation = await FindAsync(database, tenantId, quotationId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No quotation matches the identifier.");

        var lines = await LinesAsync(database, tenantId, quotationId, cancellationToken);
        return View(quotation, lines);
    }
}

internal static class QuotationsEndpoints
{
    internal static async Task<IResult> List(
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = SalesRequest.Limit(request);
        var cursor = SalesRequest.Cursor(request);

        var query = database.Quotations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (customerId is { } customer)
        {
            query = query.Where(x => x.CustomerId == customer);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(x => x.Status == status.Trim());

            if (status.Trim() is not (QuotationStatuses.Draft or QuotationStatuses.Confirmed or QuotationStatuses.Accepted))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "status is not a quotation status.",
                    new Dictionary<string, string> { ["status"] = "draft, confirmed, or accepted." });
            }
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await SalesPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var lineRows = rows.Count == 0
            ? []
            : await database.QuotationLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && rows.Select(r => r.Id).Contains(x.QuotationId))
                .ToListAsync(cancellationToken);

        var byQuotation = lineRows.GroupBy(x => x.QuotationId).ToDictionary(x => x.Key, x => x.ToList());

        var views = rows
            .Select(row => QuotationQueries.View(row, byQuotation.GetValueOrDefault(row.Id, [])))
            .ToList();

        return Results.Ok(new PageView<QuotationView>(
            views,
            new PageMetaView(
                hasMore && rows.Count > 0 ? SalesRequest.EncodeCursor(rows[^1].Id) : null,
                hasMore)));
    }

    internal static async Task<IResult> Create(
        CreateQuotationRequest body,
        SalesDbContext database,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty || body.CustomerId == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A legal entity and a customer are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["customerId"] = "Required.",
                });
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A quotation requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("SALES_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        await SalesPartners.EnsureCustomerAsync(partners, body.CustomerId, cancellationToken);

        var quotationDate = SalesFormat.EnsureDate(body.QuotationDate, "quotationDate");
        var requestedDeliveryDate = SalesFormat.EnsureDate(body.RequestedDeliveryDate, "requestedDeliveryDate");
        var maxDiscount = SalesSettings.MaxDiscountPercent(configuration);
        var quotationId = Guid.NewGuid();
        var lines = new List<QuotationLine>(body.Lines.Count);

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var payload = body.Lines[index];
            var field = $"lines[{index}]";

            if (payload.ItemId == Guid.Empty)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "Every line requires an item.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = "Required." });
            }

            var quantity = SalesFormat.ParseQuantity(payload.Quantity, payload.Uom, $"{field}.quantity");
            var price = SalesFormat.ParsePrice(payload.UnitPrice, entity.BaseCurrency, $"{field}.unitPrice");
            var discount = SalesFormat.ParseDiscount(payload.DiscountPercent, $"{field}.discountPercent");
            var overrideActorId = (Guid?)null;
            var overrideReason = (string?)null;

            if (discount > maxDiscount)
            {
                if (!session.Holds(SalesPermissions.OrderApprove))
                {
                    throw new Rejection(
                        "SALES_DISCOUNT_OVERRIDE_REQUIRED",
                        $"The discount exceeds the configured maximum of {maxDiscount:0.0000} percent.",
                        new Dictionary<string, string> { [$"{field}.discountPercent"] = "Requires sales.order.approve." });
                }

                overrideReason = SalesFormat.Text(payload.DiscountOverrideReason, $"{field}.discountOverrideReason", 500, true);
                overrideActorId = session.UserId;
            }

            lines.Add(new QuotationLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                QuotationId = quotationId,
                LineNumber = index + 1,
                ItemId = payload.ItemId,
                Quantity = quantity.Value,
                Uom = quantity.Uom,
                UnitPrice = price.Amount,
                PriceSource = SalesSources.Manual,
                DiscountPercent = discount,
                AppliedMaxDiscountPercent = maxDiscount,
                DiscountOverrideActorId = overrideActorId,
                DiscountOverrideReason = overrideReason,
                Currency = price.Currency,
                LineAmount = SalesFormat.LineAmount(quantity.Value, price.Amount, discount),
            });
        }

        var total = SalesFormat.RoundMoney(lines.Sum(x => x.LineAmount));
        var validityDays = SalesSettings.QuotationValidityDays(configuration);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "quotation", body.LegalEntityId),
            cancellationToken);

        var quotation = new Quotation
        {
            Id = quotationId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = body.LegalEntityId,
            CustomerId = body.CustomerId,
            Status = QuotationStatuses.Draft,
            QuotationDate = quotationDate,
            RequestedDeliveryDate = requestedDeliveryDate,
            ValidityEndDate = quotationDate.AddDays(validityDays),
            Currency = entity.BaseCurrency,
            TotalAmount = total,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.Quotations.Add(quotation);
        database.QuotationLines.AddRange(lines);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "QuotationCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    quotation.QuotationDate,
                    quotation.ValidityEndDate,
                    quotation.Currency,
                    quotation.TotalAmount,
                    lines = lines.Select(x => new
                    {
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.UnitPrice,
                        x.DiscountPercent,
                        x.LineAmount,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
            new AuditEntry(
                "created",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                null,
                new { quotation.DocumentNumber, quotation.CustomerId, quotation.TotalAmount, lineCount = lines.Count }),
            cancellationToken);

        SalesRequest.SetVersionHeader(context, quotation.Version);
        return Results.Created(
            $"/api/v1/quotations/{quotation.Id}",
            QuotationQueries.View(quotation, lines));
    }

    internal static async Task<IResult> Get(
        Guid quotationId,
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.Read);
        var quotation = await QuotationQueries.FindAsync(
            database,
            session.RequiredTenantId,
            quotationId,
            cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No quotation matches the identifier.");

        var lines = await QuotationQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            quotationId,
            cancellationToken);

        SalesRequest.SetVersionHeader(context, quotation.Version);
        return Results.Ok(QuotationQueries.View(quotation, lines));
    }

    internal static async Task<IResult> Accept(
        Guid quotationId,
        SalesDbContext database,
        ILegalEntityDirectory legalEntities,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.OrderManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var quotation = await QuotationQueries.LockAsync(database, tenantId, quotationId, cancellationToken);
        SalesRequest.RequireVersion(request, quotation.Version);

        if (quotation.Status == QuotationStatuses.Accepted)
        {
            await transaction.RollbackAsync(cancellationToken);
            var acceptedLines = await QuotationQueries.LinesAsync(database, tenantId, quotationId, cancellationToken);
            SalesRequest.SetVersionHeader(context, quotation.Version);
            return Results.Ok(QuotationQueries.View(quotation, acceptedLines));
        }

        if (quotation.Status is not (QuotationStatuses.Draft or QuotationStatuses.Confirmed))
        {
            throw new Rejection(
                "SALES_QUOTATION_TRANSITION_INVALID",
                $"A quotation in {quotation.Status} cannot be accepted.",
                new Dictionary<string, string> { ["status"] = quotation.Status });
        }

        var entity = await legalEntities.Get(quotation.LegalEntityId, cancellationToken);

        if (SalesFormat.BusinessDate(entity.TimeZone, now) > quotation.ValidityEndDate)
        {
            throw new Rejection(
                "SALES_QUOTATION_EXPIRED",
                "The quotation passed its validity end date.",
                new Dictionary<string, string> { ["validityEndDate"] = quotation.ValidityEndDate.ToString("yyyy-MM-dd") });
        }

        var updated = quotation with
        {
            Version = quotation.Version + 1,
            Status = QuotationStatuses.Accepted,
            AcceptedAt = now,
            UpdatedAt = now,
        };

        database.Entry(quotation).CurrentValues.SetValues(updated);

        var lines = await QuotationQueries.LinesAsync(
            database,
            tenantId,
            quotationId,
            cancellationToken);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "QuotationAccepted",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId = quotation.Id,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    quotation.TotalAmount,
                    quotation.Currency,
                    acceptedAt = now,
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await SalesAudit.AppendAsync(
            services,
            new AuditEntry(
                "accepted",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                new { status = quotation.Status, quotation.Version },
                new { status = updated.Status, updated.Version, acceptedAt = now }),
            cancellationToken);

        SalesRequest.SetVersionHeader(context, updated.Version);
        return Results.Ok(QuotationQueries.View(updated, lines));
    }
}
