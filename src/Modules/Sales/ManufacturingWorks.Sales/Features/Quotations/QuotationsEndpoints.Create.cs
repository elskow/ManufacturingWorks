using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static async Task<IResult> Create(
        CreateQuotationRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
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
                "A quotation requires at least one line.",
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

        var quotationDate = Format.EnsureDate(body.QuotationDate, "quotationDate");
        var requestedDeliveryDate = Format.EnsureDate(body.RequestedDeliveryDate, "requestedDeliveryDate");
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
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every line requires an item.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = "Required." });
            }

            var settings = await SalesItems.RequireSellableSettingsAsync(items, tenantId, payload.ItemId, body.LegalEntityId, cancellationToken);
            var quantity = SalesFormat.ParseQuantity(payload.Quantity, payload.Uom ?? settings.SalesUomCode, $"{field}.quantity");
            var (_, baseQuantity, baseUom) = await SalesItems.BaseAsync(
                items,
                uomConverter,
                tenantId,
                payload.ItemId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);
            decimal basePrice;
            string priceSource;
            Guid? priceReferenceId;
            string currency;

            if (payload.UnitPrice is not null)
            {
                var price = SalesFormat.ParsePrice(payload.UnitPrice, entity.BaseCurrency, $"{field}.unitPrice");
                basePrice = SalesItems.ConvertedUnitPrice(quantity.Value, baseQuantity, price.Amount);
                priceSource = SalesSources.Manual;
                priceReferenceId = null;
                currency = price.Currency;
            }
            else
            {
                var resolved = await SalesPricing.ResolveAsync(
                    priceResolver,
                    tenantId,
                    body.LegalEntityId,
                    body.CustomerId,
                    payload.ItemId,
                    quotationDate,
                    quantity.Uom,
                    entity.BaseCurrency,
                    $"{field}.unitPrice",
                    cancellationToken);
                basePrice = SalesItems.ConvertedUnitPrice(quantity.Value, baseQuantity, resolved.UnitPrice);
                priceSource = resolved.Source;
                priceReferenceId = resolved.ReferenceId;
                currency = resolved.CurrencyCode;
            }

            var discount = SalesFormat.ParseDiscount(payload.DiscountPercent, $"{field}.discountPercent");
            var overrideActorId = (Guid?)null;
            var overrideReason = (string?)null;

            if (discount > maxDiscount)
            {
                if (!await scopeAuthorizer.Allows(SalesPermissions.DiscountOverride, body.LegalEntityId, cancellationToken))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DISCOUNT_OVERRIDE_REQUIRED,
                        $"The discount exceeds the configured maximum of {maxDiscount:0.0000} percent.",
                        new Dictionary<string, string> { [$"{field}.discountPercent"] = "Requires sales.discount.override." });
                }

                overrideReason = Format.Text(payload.DiscountOverrideReason, $"{field}.discountOverrideReason", 500, true);
                overrideActorId = session.UserId;
            }

            lines.Add(new QuotationLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                QuotationId = quotationId,
                LineNumber = index + 1,
                ItemId = payload.ItemId,
                Quantity = baseQuantity,
                Uom = baseUom,
                UnitPrice = basePrice,
                PriceSource = priceSource,
                PriceReferenceId = priceReferenceId,
                DiscountPercent = discount,
                AppliedMaxDiscountPercent = maxDiscount,
                DiscountOverrideActorId = overrideActorId,
                DiscountOverrideReason = overrideReason,
                Currency = currency,
                LineAmount = SalesFormat.LineAmount(baseQuantity, basePrice, discount),
            });
        }

        var total = Amounts.RoundMoney(lines.Sum(x => x.LineAmount));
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
                        x.PriceSource,
                        x.PriceReferenceId,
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
                "created",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                null,
                new { quotation.DocumentNumber, quotation.CustomerId, quotation.TotalAmount, lineCount = lines.Count }),
            cancellationToken);

        context.SetVersionHeader(quotation.Version);
        return Results.Created(
            $"/api/v1/quotations/{quotation.Id}",
            QuotationQueries.View(quotation, lines));
    }
}
