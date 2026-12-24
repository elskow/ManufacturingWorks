using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal sealed record InboundSalesOrderLine(
    Guid ItemId,
    QuantityPayload? Quantity,
    string? Uom,
    Guid WarehouseId,
    Guid? StorageLocationId = null,
    Guid? LotId = null,
    Guid? SerialId = null,
    DateOnly? RequiredDate = null,
    MoneyPayload? UnitPrice = null,
    string? DiscountPercent = null,
    string? DiscountOverrideReason = null);

internal sealed record InboundSalesOrderRequest(
    string? ExternalSystem,
    string? ExternalId,
    Guid LegalEntityId,
    Guid CustomerId,
    DateOnly OrderDate,
    DateOnly RequestedDeliveryDate,
    IReadOnlyList<InboundSalesOrderLine>? Lines,
    string? CustomerPurchaseOrderNumber = null,
    DateOnly? CustomerPurchaseOrderDate = null,
    ShipToSnapshotPayload? ShipTo = null);

internal static class SalesOrderIntakeEndpoint
{
    private static readonly JsonSerializerOptions IntegrationJson = new(JsonSerializerDefaults.Web);

    internal static async Task<IResult> Intake(
        InboundSalesOrderRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IWarehouseDirectory warehouses,
        ILotContextReader lotContexts,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ICustomerCreditSettings customerCreditSettings,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        IInboundIntegrationInbox inbox,
        IExternalReferenceRegistry references,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        return await ProcessAsync(
            body,
            database,
            scopeAuthorizer,
            legalEntities,
            partners,
            warehouses,
            lotContexts,
            items,
            priceResolver,
            uomConverter,
            customerCreditSettings,
            numbering,
            auditTrail,
            httpContextAccessor,
            configuration,
            inbox,
            references,
            principal,
            context,
            cancellationToken);
    }

    internal static async Task<IResult> ProcessAsync(
        InboundSalesOrderRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IWarehouseDirectory warehouses,
        ILotContextReader lotContexts,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ICustomerCreditSettings customerCreditSettings,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        IInboundIntegrationInbox inbox,
        IExternalReferenceRegistry references,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.ExternalSystem) || string.IsNullOrWhiteSpace(body.ExternalId))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
                "An inbound sales order requires externalSystem and externalId.",
                new Dictionary<string, string>
                {
                    ["externalSystem"] = "Required.",
                    ["externalId"] = "Required.",
                });
        }

        var payload = JsonSerializer.Serialize(body, IntegrationJson);

        return await ProcessResolvedAsync(
            body.ExternalSystem,
            body.ExternalId,
            payload,
            _ => Task.FromResult(body),
            database,
            scopeAuthorizer,
            legalEntities,
            partners,
            warehouses,
            lotContexts,
            items,
            priceResolver,
            uomConverter,
            customerCreditSettings,
            numbering,
            auditTrail,
            httpContextAccessor,
            configuration,
            inbox,
            references,
            principal,
            context,
            cancellationToken);
    }

    internal static async Task<IResult> ProcessResolvedAsync(
        string externalSystem,
        string externalId,
        string payload,
        Func<CancellationToken, Task<InboundSalesOrderRequest>> buildRequest,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IWarehouseDirectory warehouses,
        ILotContextReader lotContexts,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ICustomerCreditSettings customerCreditSettings,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        IInboundIntegrationInbox inbox,
        IExternalReferenceRegistry references,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = context.Request.IdempotencyKey();
        var receipt = await inbox.ReceiveAsync(
            new InboundIntegrationRequest(
                tenantId,
                externalSystem,
                externalId,
                idempotencyKey,
                payload),
            cancellationToken);

        if (receipt.Duplicate)
        {
            if (receipt.Status == "processed" && receipt.ResponseJson is not null)
            {
                context.Response.Headers["X-Integration-Replay"] = "true";
                return Results.Content(receipt.ResponseJson, "application/json");
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_CONFLICT,
                receipt.Status == "failed"
                    ? "The prior delivery failed; correct the payload and submit with a new external identifier and idempotency key."
                    : "The prior delivery is still processing.");
        }

        try
        {
            var body = await buildRequest(cancellationToken);
            var lines = body.Lines?
                .Select(line => new CreateSalesOrderLinePayload(
                    line.ItemId,
                    line.Quantity,
                    line.Uom,
                    line.WarehouseId,
                    line.StorageLocationId,
                    line.LotId,
                    line.SerialId,
                    line.RequiredDate,
                    line.UnitPrice,
                    line.DiscountPercent,
                    line.DiscountOverrideReason))
                .ToList();
            var request = new CreateSalesOrderRequest(
                body.LegalEntityId,
                body.CustomerId,
                null,
                null,
                null,
                body.OrderDate,
                body.RequestedDeliveryDate,
                lines,
                body.CustomerPurchaseOrderNumber,
                body.CustomerPurchaseOrderDate,
                body.ShipTo);
            var (order, orderLines) = await SalesOrdersEndpoints.CreateCoreAsync(
                request,
                database,
                scopeAuthorizer,
                legalEntities,
                partners,
                warehouses,
                lotContexts,
                items,
                priceResolver,
                uomConverter,
                customerCreditSettings,
                numbering,
                auditTrail,
                httpContextAccessor,
                configuration,
                principal,
                context,
                cancellationToken);
            var view = SalesOrderQueries.View(order, orderLines);

            await references.UpsertAsync(
                tenantId,
                "sales",
                nameof(SalesOrder),
                order.Id,
                externalSystem,
                externalId,
                cancellationToken);

            await inbox.MarkProcessedAsync(
                tenantId,
                receipt.Id,
                JsonSerializer.Serialize(view, IntegrationJson),
                cancellationToken);

            return Results.Created($"/api/v1/sales-orders/{order.Id}", view);
        }
        catch (Rejection rejection)
        {
            await inbox.MarkFailedAsync(
                tenantId,
                receipt.Id,
                $"{rejection.Code}: {rejection.Message}",
                cancellationToken);
            throw;
        }
    }
}
