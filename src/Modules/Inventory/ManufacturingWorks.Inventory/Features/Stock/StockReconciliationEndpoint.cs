using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Inventory;

internal static class StockReconciliationEndpoint
{
    internal static async Task<IResult> Handle(
        Guid? legalEntityId,
        Guid? itemId,
        StockReconciliationReader reader,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for stock reconciliation.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var session = principal.Session();
        await scopeAuthorizer.Demand(InventoryPermissions.StockRead, entityId, cancellationToken);

        return Results.Ok(
            await reader.Read(
                session.RequiredTenantId,
                entityId,
                itemId is { } item && item != Guid.Empty ? item : null,
                cancellationToken));
    }
}
