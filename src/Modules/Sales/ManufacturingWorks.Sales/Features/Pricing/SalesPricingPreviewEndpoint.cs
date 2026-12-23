using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Sales;

internal sealed record SalesPricePreviewRequest(
    Guid LegalEntityId,
    Guid CustomerId,
    Guid ItemId,
    QuantityPayload? Quantity,
    string? Uom,
    DateOnly? PricingDate);

internal sealed record SalesPricePreviewView(
    MoneyView UnitPrice,
    string PriceSource,
    Guid? PriceReferenceId,
    string? PriceListCode,
    QuantityView? PriceBreakMinimumQuantity,
    string Currency);

internal static class SalesPricingPreviewEndpoint
{
    internal static async Task<IResult> Preview(
        SalesPricePreviewRequest body,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings customerCreditSettings,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        Format.EnsureIdentifier(body.CustomerId, "customerId");
        Format.EnsureIdentifier(body.ItemId, "itemId");
        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, body.LegalEntityId, cancellationToken);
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
            entity.LegalEntityId,
            cancellationToken);
        var settings = await SalesItems.RequireSellableSettingsAsync(
            items,
            tenantId,
            body.ItemId,
            entity.LegalEntityId,
            cancellationToken);
        var quantity = SalesFormat.ParseQuantity(
            body.Quantity,
            body.Uom ?? settings.SalesUomCode,
            "quantity");
        var (_, baseQuantity, baseUom) = await SalesItems.BaseAsync(
            items,
            uomConverter,
            tenantId,
            body.ItemId,
            quantity.Value,
            quantity.Uom,
            cancellationToken);
        var pricingDate = Format.EnsureDate(
            body.PricingDate ?? DateOnly.FromDateTime(DateTime.UtcNow),
            "pricingDate");
        var resolved = await SalesPricing.ResolveAsync(
            priceResolver,
            tenantId,
            entity.LegalEntityId,
            body.CustomerId,
            body.ItemId,
            pricingDate,
            quantity.Value,
            quantity.Uom,
            entity.BaseCurrency,
            "unitPrice",
            cancellationToken);
        var unitPrice = SalesItems.ConvertedUnitPrice(quantity.Value, baseQuantity, resolved.UnitPrice);

        return Results.Ok(new SalesPricePreviewView(
            Format.Money(unitPrice, resolved.CurrencyCode),
            resolved.Source,
            resolved.ReferenceId,
            resolved.PriceListCode,
            resolved.PriceBreakMinimumQuantity is { } breakMinimum
                ? Format.Quantity(breakMinimum, baseUom)
                : null,
            resolved.CurrencyCode));
    }
}
