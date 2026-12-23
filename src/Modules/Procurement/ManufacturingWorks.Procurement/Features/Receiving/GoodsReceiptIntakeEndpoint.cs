using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ManufacturingWorks.Procurement;

internal sealed record InboundGoodsReceiptRequest(
    string? ExternalSystem,
    string? ExternalId,
    Guid LegalEntityId,
    Guid PurchaseOrderId,
    Guid? SupplierId,
    Guid WarehouseId,
    Guid? StorageLocationId,
    DateTimeOffset? ReceivedAt,
    IReadOnlyList<CreateGoodsReceiptLinePayload>? Lines);

internal static class GoodsReceiptIntakeEndpoint
{
    private static readonly JsonSerializerOptions IntegrationJson = new(JsonSerializerDefaults.Web);

    internal static async Task<IResult> Intake(
        InboundGoodsReceiptRequest body,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IWarehouseDirectory warehouses,
        IExchangeRateReader fxRates,
        IStockMovementPostings stockMovements,
        IAccountingPosting accounting,
        ITrackingDirectory tracking,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IUomConverter uomConverter,
        IInboundIntegrationInbox inbox,
        IExternalReferenceRegistry references,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = context.Request.IdempotencyKey();

        if (string.IsNullOrWhiteSpace(body.ExternalSystem) || string.IsNullOrWhiteSpace(body.ExternalId))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
                "An inbound goods receipt requires externalSystem and externalId.",
                new Dictionary<string, string>
                {
                    ["externalSystem"] = "Required.",
                    ["externalId"] = "Required.",
                });
        }

        var payload = JsonSerializer.Serialize(body, IntegrationJson);
        var receipt = await inbox.ReceiveAsync(
            new InboundIntegrationRequest(
                tenantId,
                body.ExternalSystem,
                body.ExternalId,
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
            var (view, created) = await GoodsReceiptsEndpoints.CreateCoreAsync(
                database,
                scopeAuthorizer,
                items,
                legalEntities,
                warehouses,
                fxRates,
                stockMovements,
                accounting,
                tracking,
                numbering,
                auditTrail,
                httpContextAccessor,
                principal,
                context.Request,
                context,
                new CreateGoodsReceiptRequest(
                    body.LegalEntityId,
                    body.PurchaseOrderId,
                    body.WarehouseId,
                    body.StorageLocationId,
                    body.ReceivedAt,
                    body.Lines,
                    body.SupplierId),
                uomConverter,
                cancellationToken);

            await references.UpsertAsync(
                tenantId,
                "procurement",
                "GoodsReceipt",
                view.Id,
                body.ExternalSystem,
                body.ExternalId,
                cancellationToken);

            await inbox.MarkProcessedAsync(
                tenantId,
                receipt.Id,
                JsonSerializer.Serialize(view, IntegrationJson),
                cancellationToken);

            return created
                ? Results.Created($"/api/v1/goods-receipts/{view.Id}", view)
                : Results.Ok(view);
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
