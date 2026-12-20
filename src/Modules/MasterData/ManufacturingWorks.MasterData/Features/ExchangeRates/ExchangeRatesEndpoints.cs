using System.Globalization;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed class ExchangeRateReader(MasterDataDbContext database) : IExchangeRateReader
{
    public async Task<decimal?> GetRateAsync(
        Guid tenantId,
        string fromCurrency,
        string toCurrency,
        DateOnly onDate,
        CancellationToken cancellationToken)
    {
        var from = fromCurrency.Trim().ToUpperInvariant();
        var to = toCurrency.Trim().ToUpperInvariant();

        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            return 1m;
        }

        var rate = await database.ExchangeRates
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.FromCurrency == from
                && x.ToCurrency == to
                && x.EffectiveFrom <= onDate)
            .OrderByDescending(x => x.EffectiveFrom)
            .Select(x => (decimal?)x.Rate)
            .FirstOrDefaultAsync(cancellationToken);

        return rate;
    }
}

internal sealed record ExchangeRateResponse(
    Guid Id,
    string FromCurrency,
    string ToCurrency,
    string Rate,
    string EffectiveFrom,
    int Version);

internal sealed record ExchangeRateCreateRequest(
    string? FromCurrency,
    string? ToCurrency,
    string? Rate,
    string? EffectiveFrom);

internal sealed record ExchangeRateUpdateRequest(string? Rate);

internal static class ExchangeRateFormat
{
    internal static ExchangeRateResponse View(ExchangeRate rate) => new(
        rate.Id,
        rate.FromCurrency,
        rate.ToCurrency,
        rate.Rate.ToString("0.00000000", CultureInfo.InvariantCulture),
        rate.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        rate.Version);

    internal static decimal ParseRate(string? value, string field)
    {
        if (!decimal.TryParse(value?.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate)
            || rate <= 0)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "An exchange rate is a positive decimal number.",
                new Dictionary<string, string> { [field] = "Greater than zero." });
        }

        return Amounts.RoundRate(rate);
    }

    internal static DateOnly ParseEffectiveFrom(string? value)
    {
        if (!DateOnly.TryParseExact(value?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "An exchange rate effective date uses the yyyy-MM-dd format.",
                new Dictionary<string, string> { ["effectiveFrom"] = "yyyy-MM-dd." });
        }

        return date;
    }
}

internal static class ExchangeRatesCreateEndpoint
{
    internal static async Task<IResult> Handle(
        ExchangeRateCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);
        var fromCurrency = await CurrencyCatalog.RequireActiveAsync(database, tenantId, request.FromCurrency, "fromCurrency", cancellationToken);
        var toCurrency = await CurrencyCatalog.RequireActiveAsync(database, tenantId, request.ToCurrency, "toCurrency", cancellationToken);

        if (string.Equals(fromCurrency, toCurrency, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "An exchange rate converts between two different currencies.",
                new Dictionary<string, string> { ["toCurrency"] = "Different from fromCurrency." });
        }

        var rate = ExchangeRateFormat.ParseRate(request.Rate, "rate");
        var effectiveFrom = ExchangeRateFormat.ParseEffectiveFrom(request.EffectiveFrom);

        var exists = await database.ExchangeRates
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.FromCurrency == fromCurrency
                    && x.ToCurrency == toCurrency
                    && x.EffectiveFrom == effectiveFrom,
                cancellationToken);

        if (exists)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                "An exchange rate for this pair and effective date already exists.",
                new Dictionary<string, string> { ["effectiveFrom"] = "One rate per pair and date; patch the existing rate." });
        }

        var entity = new ExchangeRate
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            FromCurrency = fromCurrency,
            ToCurrency = toCurrency,
            Rate = rate,
            EffectiveFrom = effectiveFrom,
        };
        database.ExchangeRates.Add(entity);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                "An exchange rate for this pair and effective date already exists.",
                new Dictionary<string, string> { ["effectiveFrom"] = "One rate per pair and date; patch the existing rate." });
        }

        var after = ExchangeRateFormat.View(entity);
        await auditTrail.Append(
            new AuditEntry("exchange_rate.create", "exchange_rate", entity.Id, Guid.Empty, null, after),
            cancellationToken);
        httpContext.SetVersionHeader(after.Version);

        return Results.Created($"/api/v1/exchange-rates/{entity.Id}", after);
    }
}

internal static class ExchangeRatesListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = httpContext.Request.Limit();

        var query = database.ExchangeRates
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        var fromCurrency = httpContext.Request.Query["fromCurrency"].ToString().Trim().ToUpperInvariant();

        if (fromCurrency.Length == 3)
        {
            query = query.Where(x => x.FromCurrency == fromCurrency);
        }

        var toCurrency = httpContext.Request.Query["toCurrency"].ToString().Trim().ToUpperInvariant();

        if (toCurrency.Length == 3)
        {
            query = query.Where(x => x.ToCurrency == toCurrency);
        }

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var items = rows.Select(ExchangeRateFormat.View).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new PageView<ExchangeRateResponse>(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class ExchangeRatesUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid id,
        ExchangeRateUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemManage);

        var rate = await database.ExchangeRates
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == id, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The exchange rate does not exist.");

        var nextRate = request.Rate is null ? rate.Rate : ExchangeRateFormat.ParseRate(request.Rate, "rate");
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, rate.Version);

        if (nextRate == rate.Rate)
        {
            httpContext.SetVersionHeader(rate.Version);
            return Results.Ok(ExchangeRateFormat.View(rate));
        }

        var nextVersion = rate.Version + 1;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.ExchangeRates
            .Where(x => x.Id == rate.Id && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Rate, nextRate)
                    .SetProperty(x => x.Version, nextVersion),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {rate.Version}.",
                new Dictionary<string, string> { ["version"] = rate.Version.ToString() });
        }

        var afterRate = rate with { Rate = nextRate, Version = nextVersion };
        var after = ExchangeRateFormat.View(afterRate);
        await auditTrail.Append(
            new AuditEntry(
                "exchange_rate.update",
                "exchange_rate",
                rate.Id,
                Guid.Empty,
                ExchangeRateFormat.View(rate),
                after),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(after);
    }
}
