using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal static class StockDispositionsEndpoint
{
    internal static async Task<IResult> Create(
        StockStatusApplier applier,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateStockDispositionRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockPost);
        var idempotencyKey = request.IdempotencyKey();
        var reference = (body.DispositionRef ?? "").Trim();
        var quantity = InventoryFormat.ParseQuantity(body.Quantity, "quantity");

        var replay = await applier.LoadByKeyAsync(session.RequiredTenantId, idempotencyKey, cancellationToken);

        if (replay is not null)
        {
            return Results.Ok(StockStatusApplier.View(replay));
        }

        var result = await applier.ApplyCoreAsync(
            session.RequiredTenantId,
            session.UserId,
            InventoryRequestContext.CorrelationId(httpContextAccessor.HttpContext),
            body.LegalEntityId,
            null,
            null,
            reference,
            [
                new DispositionLine(
                    body.ItemId,
                    body.WarehouseId,
                    body.StorageLocationId,
                    quantity.Value,
                    quantity.Uom,
                    body.TargetStatus ?? "",
                    body.LotId,
                    body.SerialId),
            ],
            idempotencyKey,
            body.SourceStatus ?? StockStatuses.QualityHold,
            cancellationToken);

        return Results.Created($"/api/v1/stock-dispositions/{result.Header.Id}", StockStatusApplier.View(result));
    }
}
