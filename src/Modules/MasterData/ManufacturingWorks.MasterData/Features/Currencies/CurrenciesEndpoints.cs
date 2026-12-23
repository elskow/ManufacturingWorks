using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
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

    internal static bool IsDefault(string code) =>
        Seeded.Any(entry => string.Equals(entry.Code, code, StringComparison.Ordinal));

    internal static async Task SeedAsync(
        MasterDataDbContext database,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (await database.Currencies
                .AsNoTracking()
                .AnyAsync(x => x.TenantId == tenantId, cancellationToken))
        {
            return;
        }

        foreach (var (code, minorUnits) in Seeded)
        {
            var id = Guid.NewGuid();

            await database.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO masterdata.currencies (id, tenant_id, code, minor_units, is_active, version) VALUES ({id}, {tenantId}, {code}, {minorUnits}, TRUE, 1) ON CONFLICT (tenant_id, code) DO NOTHING",
                cancellationToken);
        }
    }

    internal static async Task<string> RequireActiveAsync(
        MasterDataDbContext database,
        Guid tenantId,
        string? value,
        string field,
        CancellationToken cancellationToken)
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length != 3 || !code.All(char.IsAsciiLetter))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CURRENCY_UNKNOWN,
                "The currency is not part of the tenant currency catalog.",
                new Dictionary<string, string> { [field] = "A three-letter active currency code." });
        }

        await SeedAsync(database, tenantId, cancellationToken);

        var exists = await database.Currencies
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == code && x.IsActive, cancellationToken);

        if (!exists)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CURRENCY_UNKNOWN,
                "The currency is not part of the tenant currency catalog.",
                new Dictionary<string, string> { [field] = "A three-letter active currency code." });
        }

        return code;
    }
}

internal sealed record CurrencyCreateRequest(string Code, int? MinorUnits, bool? IsActive);

internal static class CurrenciesCreateEndpoint
{
    internal static async Task<IResult> Handle(
        CurrencyCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var code = (request.Code ?? "").Trim().ToUpperInvariant();

        if (!CurrencyCodes.IsIso4217(code))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CURRENCY_INVALID,
                "The currency code is not an ISO 4217 alphabetic code.",
                new Dictionary<string, string> { ["code"] = "A three-letter ISO 4217 code." });
        }

        var minorUnits = request.MinorUnits ?? 2;

        if (minorUnits is < 0 or > 3)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "Minor units are between 0 and 3.",
                new Dictionary<string, string> { ["minorUnits"] = "0 to 3." });
        }

        await CurrencyCatalog.SeedAsync(database, tenantId, cancellationToken);

        var exists = await database.Currencies
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken);

        if (exists)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                "A currency with this code already exists.",
                new Dictionary<string, string> { ["code"] = "A currency code not used by this tenant." });
        }

        var currency = new Currency
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Code = code,
            MinorUnits = minorUnits,
            IsActive = request.IsActive ?? true,
            Version = 1,
        };
        database.Currencies.Add(currency);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                "A currency with this code already exists.",
                new Dictionary<string, string> { ["code"] = "A currency code not used by this tenant." });
        }

        var after = new CurrencyResponse(currency.Code, currency.MinorUnits, currency.IsActive, currency.Version);
        await auditTrail.Append(
            new AuditEntry("currency.create", "currency", currency.Id, Guid.Empty, null, after),
            cancellationToken);
        httpContext.SetVersionHeader(after.Version);

        return Results.Created($"/api/v1/currencies/{currency.Code}", after);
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
        await CurrencyCatalog.SeedAsync(database, tenantId, cancellationToken);
        var limit = httpContext.Request.Limit();

        var query = database.Currencies
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var items = rows
            .Select(x => new CurrencyResponse(x.Code, x.MinorUnits, x.IsActive, x.Version))
            .ToList();

        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new CurrencyPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal sealed record CurrencyUpdateRequest(int? MinorUnits, bool? IsActive);

internal static class CurrenciesUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        string code,
        CurrencyUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var normalized = code.Trim().ToUpperInvariant();
        await CurrencyCatalog.SeedAsync(database, tenantId, cancellationToken);

        var currency = await database.Currencies
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Code == normalized, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The currency does not exist.");

        if (request.MinorUnits is null && request.IsActive is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A currency update carries minorUnits or isActive.",
                new Dictionary<string, string> { ["minorUnits"] = "Provide minorUnits or isActive." });
        }

        if (request.MinorUnits is { } minorUnits && minorUnits is < 0 or > 4)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "Minor units are between 0 and 4.",
                new Dictionary<string, string> { ["minorUnits"] = "0 to 4." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, currency.Version);
        var nextMinorUnits = request.MinorUnits ?? currency.MinorUnits;
        var nextIsActive = request.IsActive ?? currency.IsActive;

        if (nextMinorUnits == currency.MinorUnits && nextIsActive == currency.IsActive)
        {
            httpContext.SetVersionHeader(currency.Version);
            return Results.Ok(new CurrencyResponse(currency.Code, currency.MinorUnits, currency.IsActive, currency.Version));
        }

        var nextVersion = currency.Version + 1;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Currencies
            .Where(x => x.Id == currency.Id && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.MinorUnits, nextMinorUnits)
                    .SetProperty(x => x.IsActive, nextIsActive)
                    .SetProperty(x => x.Version, nextVersion),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {currency.Version}.",
                new Dictionary<string, string> { ["version"] = currency.Version.ToString() });
        }

        var after = new CurrencyResponse(currency.Code, nextMinorUnits, nextIsActive, nextVersion);
        await auditTrail.Append(
            new AuditEntry(
                "currency.update",
                "currency",
                currency.Id,
                Guid.Empty,
                new CurrencyResponse(currency.Code, currency.MinorUnits, currency.IsActive, currency.Version),
                after),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(after);
    }
}

internal static class CurrenciesDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        string code,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var normalized = code.Trim().ToUpperInvariant();
        await CurrencyCatalog.SeedAsync(database, tenantId, cancellationToken);

        var currency = await database.Currencies
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Code == normalized, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The currency does not exist.");

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, currency.Version);

        if (!currency.IsActive)
        {
            httpContext.SetVersionHeader(currency.Version);
            return Results.Ok(new CurrencyResponse(currency.Code, currency.MinorUnits, currency.IsActive, currency.Version));
        }

        var nextVersion = currency.Version + 1;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.Currencies
            .Where(x => x.Id == currency.Id && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, nextVersion),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {currency.Version}.",
                new Dictionary<string, string> { ["version"] = currency.Version.ToString() });
        }

        var after = new CurrencyResponse(currency.Code, currency.MinorUnits, false, nextVersion);
        await auditTrail.Append(
            new AuditEntry(
                "currency.deactivate",
                "currency",
                currency.Id,
                Guid.Empty,
                new CurrencyResponse(currency.Code, currency.MinorUnits, currency.IsActive, currency.Version),
                after),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(after);
    }
}
