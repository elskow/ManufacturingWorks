using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Sales;

internal sealed record QuotationDraft(
    DateOnly QuotationDate,
    DateOnly RequestedDeliveryDate,
    DateOnly ValidityEndDate,
    decimal TotalAmount,
    List<QuotationRevisionLine> Lines);

internal static class QuotationComposer
{
    internal static async Task<QuotationDraft> BuildAsync(
        Guid tenantId,
        LegalEntitySnapshot entity,
        Guid customerId,
        DateOnly quotationDate,
        DateOnly requestedDeliveryDate,
        IReadOnlyList<CreateQuotationLinePayload>? payloadLines,
        Guid revisionId,
        Guid actorUserId,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        IScopeAuthorizer scopeAuthorizer,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.SALES_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        await SalesPartners.EnsureCustomerAsync(
            partners,
            customerCreditSettings,
            tenantId,
            customerId,
            entity.LegalEntityId,
            cancellationToken);

        if (payloadLines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A quotation requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var maxDiscount = SalesSettings.MaxDiscountPercent(configuration);
        var lines = new List<QuotationRevisionLine>(payloadLines.Count);

        for (var index = 0; index < payloadLines.Count; index++)
        {
            var payload = payloadLines[index];
            var field = $"lines[{index}]";

            if (payload.ItemId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "Every line requires an item.",
                    new Dictionary<string, string> { [$"{field}.itemId"] = "Required." });
            }

            var settings = await SalesItems.RequireSellableSettingsAsync(
                items,
                tenantId,
                payload.ItemId,
                entity.LegalEntityId,
                cancellationToken);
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
            string? priceListCode;
            decimal? priceBreakMinimumQuantity;
            string currency;

            if (payload.UnitPrice is not null)
            {
                var price = SalesFormat.ParsePrice(payload.UnitPrice, entity.BaseCurrency, $"{field}.unitPrice");
                basePrice = SalesItems.ConvertedUnitPrice(quantity.Value, baseQuantity, price.Amount);
                priceSource = SalesSources.Manual;
                priceReferenceId = null;
                priceListCode = null;
                priceBreakMinimumQuantity = null;
                currency = price.Currency;
            }
            else
            {
                var resolved = await SalesPricing.ResolveAsync(
                    priceResolver,
                    tenantId,
                    entity.LegalEntityId,
                    customerId,
                    payload.ItemId,
                    quotationDate,
                    quantity.Value,
                    quantity.Uom,
                    entity.BaseCurrency,
                    $"{field}.unitPrice",
                    cancellationToken);
                basePrice = SalesItems.ConvertedUnitPrice(quantity.Value, baseQuantity, resolved.UnitPrice);
                priceSource = resolved.Source;
                priceReferenceId = resolved.ReferenceId;
                priceListCode = resolved.PriceListCode;
                priceBreakMinimumQuantity = resolved.PriceBreakMinimumQuantity;
                currency = resolved.CurrencyCode;
            }

            var discount = SalesFormat.ParseDiscount(payload.DiscountPercent, $"{field}.discountPercent");
            var overrideActorId = (Guid?)null;
            var overrideReason = (string?)null;

            if (discount > maxDiscount)
            {
                if (!await scopeAuthorizer.Allows(SalesPermissions.DiscountOverride, entity.LegalEntityId, cancellationToken))
                {
                    throw new Rejection(
                        RejectionCodes.SALES_DISCOUNT_OVERRIDE_REQUIRED,
                        $"The discount exceeds the configured maximum of {maxDiscount:0.0000} percent.",
                        new Dictionary<string, string> { [$"{field}.discountPercent"] = "Requires sales.discount.override." });
                }

                overrideReason = Format.Text(payload.DiscountOverrideReason, $"{field}.discountOverrideReason", 500, true);
                overrideActorId = actorUserId;
            }

            lines.Add(new QuotationRevisionLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RevisionId = revisionId,
                LineNumber = index + 1,
                ItemId = payload.ItemId,
                Quantity = baseQuantity,
                Uom = baseUom,
                UnitPrice = basePrice,
                PriceSource = priceSource,
                PriceReferenceId = priceReferenceId,
                PriceListCode = priceListCode,
                PriceBreakMinimumQuantity = priceBreakMinimumQuantity,
                DiscountPercent = discount,
                AppliedMaxDiscountPercent = maxDiscount,
                DiscountOverrideActorId = overrideActorId,
                DiscountOverrideReason = overrideReason,
                Currency = currency,
                LineAmount = SalesFormat.LineAmount(baseQuantity, basePrice, discount),
            });
        }

        var total = Amounts.RoundMoney(lines.Sum(x => x.LineAmount));
        var validityEndDate = quotationDate.AddDays(SalesSettings.QuotationValidityDays(configuration));
        return new QuotationDraft(quotationDate, requestedDeliveryDate, validityEndDate, total, lines);
    }
}
