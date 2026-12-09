using System.Globalization;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ManufacturingWorks.Accounting;

internal static class AccountingPermissions
{
    internal const string Read = "accounting.read";
    internal const string JournalManage = "accounting.journal.manage";
    internal const string JournalPost = "accounting.journal.post";
    internal const string AccountManage = "accounting.account.manage";
    internal const string SubledgerManage = "accounting.subledger.manage";
    internal const string LedgerPost = "accounting.ledger.post";
    internal const string MatchOverride = "accounting.invoice.match.override";
}

internal static class AccountTypes
{
    internal const string Asset = "asset";
    internal const string Liability = "liability";
    internal const string Equity = "equity";
    internal const string Revenue = "revenue";
    internal const string Expense = "expense";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Asset,
        Liability,
        Equity,
        Revenue,
        Expense,
    };
}

internal static class NormalBalances
{
    internal const string Debit = "debit";
    internal const string Credit = "credit";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Debit,
        Credit,
    };
}

internal static class ControlKinds
{
    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        "inventory",
        "wip",
        "production_variance",
        "ap",
        "ar",
        "tax",
        ControlRoles.Ap,
        ControlRoles.Ar,
        ControlRoles.TaxOutput,
        ControlRoles.TaxInput,
        ControlRoles.Revenue,
        ControlRoles.Expense,
        ControlRoles.GrIr,
        ControlRoles.Bank,
    };
}

internal static class ControlRoles
{
    internal const string Ar = "ar";
    internal const string Ap = "ap";
    internal const string TaxOutput = "tax_output";
    internal const string TaxInput = "tax_input";
    internal const string Revenue = "revenue";
    internal const string Expense = "expense";
    internal const string GrIr = "gr_ir";
    internal const string Bank = "bank";

    internal static string Describe(string role) => role.ToUpperInvariant();
}

internal static class JournalStatuses
{
    internal const string Draft = "draft";
    internal const string Posted = "posted";
    internal const string Reversed = "reversed";
    internal const string Reversal = "reversal";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Draft,
        Posted,
        Reversed,
        Reversal,
    };
}

internal static class AccountingRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The accounting module requires an active request.");

        return context.User.Session();
    }

    internal static string CorrelationId(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class AccountingRequest
{
    internal static string IdempotencyKey(HttpRequest request)
    {
        var key = request.Headers["Idempotency-Key"].ToString().Trim();

        if (key.Length is 0 or > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "Idempotency-Key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Required, at most 200 characters." });
        }

        return key;
    }

    internal static int Limit(HttpRequest request)
    {
        var raw = request.Query["limit"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return 50;
        }

        if (!int.TryParse(raw, out var limit) || limit is < 1 or > 200)
        {
            throw new Rejection("PLATFORM_PAGE_SIZE_EXCEEDED", "limit must be between 1 and 200.");
        }

        return limit;
    }

    internal static Guid? Cursor(HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var bytes = Decode(raw);

        if (bytes.Length != 16)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }

        return new Guid(bytes);
    }

    internal static string EncodeCursor(Guid id) => Encode(id.ToByteArray());

    internal readonly record struct JournalCursor(DateTimeOffset CreatedAt, Guid Id);

    internal static JournalCursor? JournalCursorValue(HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            var text = Encoding.UTF8.GetString(Decode(raw));
            var separator = text.IndexOf(':');

            if (separator < 0)
            {
                throw new FormatException();
            }

            var ticks = long.Parse(text[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture);
            var id = Guid.ParseExact(text[(separator + 1)..], "N");

            return new JournalCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }
    }

    internal static string EncodeJournalCursor(DateTimeOffset createdAt, Guid id) =>
        Encode(Encoding.UTF8.GetBytes($"{createdAt.UtcTicks}:{id:N}"));

    internal readonly record struct PeriodCursor(int Year, int Month, Guid Id);

    internal static PeriodCursor? PeriodCursorValue(HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            var text = Encoding.UTF8.GetString(Decode(raw));
            var parts = text.Split(':');

            if (parts.Length != 2 || parts[0].Length != 6)
            {
                throw new FormatException();
            }

            var year = int.Parse(parts[0][..4], CultureInfo.InvariantCulture);
            var month = int.Parse(parts[0][4..], CultureInfo.InvariantCulture);
            var id = Guid.ParseExact(parts[1], "N");

            return new PeriodCursor(year, month, id);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }
    }

    internal static string EncodePeriodCursor(int year, int month, Guid id) =>
        Encode(Encoding.UTF8.GetBytes($"{year:D4}{month:D2}:{id:N}"));

    internal static int RequireVersion(HttpRequest request, int currentVersion)
    {
        var raw = request.Headers.IfMatch.ToString().Trim().Trim('"');

        if (!int.TryParse(raw, out var version))
        {
            throw new Rejection("PLATFORM_PRECONDITION_REQUIRED", "If-Match is required and must carry the current version.");
        }

        if (version != currentVersion)
        {
            throw new Rejection(
                "PLATFORM_CONCURRENCY_CONFLICT",
                $"The record is at version {currentVersion}.",
                new Dictionary<string, string> { ["version"] = currentVersion.ToString(CultureInfo.InvariantCulture) });
        }

        return currentVersion;
    }

    internal static void SetVersionHeader(HttpContext context, int version) =>
        context.Response.Headers.ETag = $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    private static byte[] Decode(string raw)
    {
        var normalized = raw.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');

        try
        {
            return Convert.FromBase64String(normalized);
        }
        catch (FormatException)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }
    }

    private static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

internal static class AccountingFormat
{
    internal static decimal RoundMoney(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);

    internal static decimal RoundRate(decimal value) =>
        Math.Round(value, 8, MidpointRounding.AwayFromZero);

    internal static decimal RoundQuantity(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

    internal static MoneyView Money(decimal value, string currency) =>
        new(value.ToString("0.0000", CultureInfo.InvariantCulture), currency);

    internal static void EnsureIdentifier(Guid value, string field)
    {
        if (value == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }
    }

    internal static string Currency(string? value, string field)
    {
        var currency = (value ?? "").Trim().ToUpperInvariant();

        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} must be a three-letter currency code.",
                new Dictionary<string, string> { [field] = "Three-letter ISO 4217 code." });
        }

        return currency;
    }

    internal static decimal ParseAmount(MoneyPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Amount)
            || !decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A monetary amount is required.",
                new Dictionary<string, string> { [$"{field}.amount"] = "A decimal amount is required." });
        }

        if (amount < 0)
        {
            throw new Rejection(
                "ACCOUNTING_AMOUNT_SIGN_INVALID",
                "A journal line carries a non-negative amount.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Non-negative." });
        }

        return RoundMoney(amount);
    }

    internal static decimal ParseSignedAmount(MoneyPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Amount)
            || !decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A monetary amount is required.",
                new Dictionary<string, string> { [$"{field}.amount"] = "A decimal amount is required." });
        }

        return RoundMoney(amount);
    }

    internal static string ParseCurrency(MoneyPayload payload, string field)
    {
        var currency = (payload.Currency ?? "").Trim().ToUpperInvariant();

        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} must be a three-letter currency code.",
                new Dictionary<string, string> { [$"{field}.currency"] = "Three-letter ISO 4217 code." });
        }

        return currency;
    }

    internal static void EnsureBaseCurrency(string currency, string baseCurrency)
    {
        if (!string.Equals(currency, baseCurrency, StringComparison.Ordinal))
        {
            throw new Rejection(
                "ACCOUNTING_CURRENCY_UNSUPPORTED",
                $"The posting currency {currency} differs from the legal entity base currency {baseCurrency}.",
                new Dictionary<string, string> { ["currency"] = baseCurrency });
        }
    }

    internal static string TrimTo(string value, int length) =>
        value.Length <= length ? value : value[..length];

    internal static string PeriodMonth(int year, int month) =>
        string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{month:D2}");
}

internal static class AccountingJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    internal static string? SerializeDimensions(IReadOnlyDictionary<string, string>? dimensions) =>
        dimensions is null or { Count: 0 } ? null : JsonSerializer.Serialize(dimensions, Options);

    internal static IReadOnlyDictionary<string, string> DeserializeDimensions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>();
        }

        return JsonSerializer.Deserialize<Dictionary<string, string>>(json, Options)
            ?? new Dictionary<string, string>();
    }
}

internal static class AccountingPeriods
{
    internal static Task<FiscalPeriod?> LockForDateAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly date,
        CancellationToken cancellationToken) =>
        database.FiscalPeriods
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.fiscal_periods
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {legalEntityId}
                  AND year = {date.Year}
                  AND month = {date.Month}
                FOR UPDATE
                """)
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);

    internal static Task<FiscalPeriod?> LockByIdAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid fiscalPeriodId,
        CancellationToken cancellationToken) =>
        database.FiscalPeriods
            .FromSqlInterpolated(
                $"""
                SELECT * FROM accounting.fiscal_periods
                WHERE tenant_id = {tenantId} AND id = {fiscalPeriodId}
                FOR UPDATE
                """)
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
}

internal static class AccountingAudit
{
    internal static async Task AppendAsync(
        IServiceProvider services,
        AuditEntry entry,
        CancellationToken cancellationToken)
    {
        if (services.GetService<IAuditTrail>() is { } trail)
        {
            await trail.Append(entry, cancellationToken);
        }
    }
}

internal static class AccountingErrors
{
    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: "23505" };
}

internal static class AccountingPaging
{
    internal static async Task<(List<T> Items, bool HasMore)> PageAsync<T>(
        IQueryable<T> query,
        int limit,
        CancellationToken cancellationToken)
    {
        var rows = await query.Take(limit + 1).ToListAsync(cancellationToken);
        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(limit);
        }

        return (rows, hasMore);
    }
}
