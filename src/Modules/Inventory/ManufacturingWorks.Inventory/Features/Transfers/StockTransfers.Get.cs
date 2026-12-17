using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal static partial class StockTransfers
{
    internal static async Task<IResult> Get(
        Guid stockTransferId,
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);
        var document = await LoadAsync(database, session.RequiredTenantId, stockTransferId, cancellationToken);

        http.SetVersionHeader(document.Header.Version);

        return Results.Ok(View(document));
    }

}
