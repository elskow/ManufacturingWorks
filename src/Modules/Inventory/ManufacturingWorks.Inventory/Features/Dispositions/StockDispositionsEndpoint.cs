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
        IScopeAuthorizer scopeAuthorizer,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        CreateStockDispositionRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.StockPost, body.WarehouseId, cancellationToken);
        var idempotencyKey = request.IdempotencyKey();
        var inspectionId = body.InspectionId is { } requestedInspection && requestedInspection != Guid.Empty
            ? requestedInspection
            : (Guid?)null;
        var nonconformanceId = body.NonconformanceId is { } requestedNonconformance && requestedNonconformance != Guid.Empty
            ? requestedNonconformance
            : (Guid?)null;
        var reference = (body.DispositionRef ?? "").Trim();
        if (reference.Length == 0)
        {
            reference = inspectionId?.ToString() ?? nonconformanceId?.ToString() ?? "";
        }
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
            inspectionId,
            nonconformanceId,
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
                    body.SerialId,
                    body.Ownership,
                    body.OwnerPartyId),
            ],
            idempotencyKey,
            cancellationToken);

        return Results.Created($"/api/v1/stock-dispositions/{result.Header.Id}", StockStatusApplier.View(result));
    }

    internal static async Task<IResult> Get(
        Guid dispositionId,
        InventoryDbContext database,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var result = await StockStatusApplier.LoadAsync(database, legalEntities, session.RequiredTenantId, dispositionId, cancellationToken);
        await scopeAuthorizer.DemandWarehouse(InventoryPermissions.StockRead, result.Lines[0].WarehouseId, cancellationToken);

        return Results.Ok(StockStatusApplier.View(result));
    }
}
