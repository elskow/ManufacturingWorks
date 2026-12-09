using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal static class CurrencyCatalog
{
    private static readonly (string Code, int MinorUnits)[] Seeded =
    [
        ("USD", 2),
        ("EUR", 2),
        ("IDR", 2),
        ("GBP", 2),
        ("SGD", 2),
        ("JPY", 0),
        ("AUD", 2),
        ("CNY", 2),
    ];

    internal static async Task SeedAsync(
        MasterDataDbContext database,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        foreach (var (code, minorUnits) in Seeded)
        {
            var id = Guid.NewGuid();

            await database.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO masterdata.currencies (id, tenant_id, code, minor_units, is_active) VALUES ({id}, {tenantId}, {code}, {minorUnits}, TRUE) ON CONFLICT (tenant_id, code) DO NOTHING",
                cancellationToken);
        }
    }
}

internal static class CurrenciesListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = MasterDataSupport.Limit(httpContext.Request);

        var query = database.Currencies
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (MasterDataSupport.Cursor(httpContext.Request) is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await MasterDataSupport.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var items = rows
            .Select(x => new CurrencyResponse(x.Code, x.MinorUnits, x.IsActive))
            .ToList();

        var nextCursor = hasMore && rows.Count > 0 ? MasterDataSupport.EncodeCursor(rows[^1].Id) : null;

        return Results.Ok(new CurrencyPageResponse(items, new PageMetadata(nextCursor, hasMore)));
    }
}
