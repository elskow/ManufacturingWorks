using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Platform.Integrations;

internal static partial class WebhookSubscriptionEndpoints
{
    internal static IResult Events(ClaimsPrincipal principal)
    {
        Tenant(principal);

        return Results.Ok(WebhookCatalog.Modules);
    }

}
