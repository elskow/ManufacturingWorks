using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Inventory;

internal static class InventorySettingsEndpoint
{
    internal static IResult Handle(IConfiguration configuration, ClaimsPrincipal principal)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);

        return Results.Ok(new InventorySettingsView(
            InventorySettings.AdjustmentApprovalThreshold(configuration),
            InventorySettings.TransitTimeoutDays(configuration),
            InventorySettings.ReservationExpiryDays(configuration)));
    }
}
