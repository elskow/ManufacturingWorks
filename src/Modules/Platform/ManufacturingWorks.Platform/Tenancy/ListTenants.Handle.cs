using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Tenancy;

internal static partial class ListTenants
{
    internal static async Task<IResult> Handle(
        PlatformDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand("platform.tenant.read");

        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.Tenants.AsNoTracking();

        if (session.TenantId is { } ownTenantId)
        {
            query = query.Where(x => x.Id == ownTenantId);
        }
        else if (!session.IsPlatformOperator)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SCOPE_FORBIDDEN, "The session reaches no tenant.");
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<TenantView>(items.Select(TenantView.From).ToList(), page));
    }
}
