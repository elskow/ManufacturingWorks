using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class AccountingPermissions
{
    internal const string Read = "accounting.read";
    internal const string JournalManage = "accounting.journal.manage";
    internal const string JournalPost = "accounting.journal.post";
    internal const string AccountManage = "accounting.account.manage";
    internal const string SubledgerManage = "accounting.subledger.manage";
    internal const string LedgerPost = "accounting.ledger.post";
    internal const string PeriodClose = "accounting.period.close";
    internal const string PeriodReopen = "accounting.period.reopen";
    internal const string TaxSubmit = "accounting.tax.submit";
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
        Expense
    };
}

internal static class NormalBalances
{
    internal const string Debit = "debit";
    internal const string Credit = "credit";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Debit,
        Credit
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
        ControlRoles.FxGainLoss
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
    internal const string Inventory = "inventory";
    internal const string Wip = "wip";
    internal const string ProductionVariance = "production_variance";
    internal const string Bank = "bank";
    internal const string FxGainLoss = "fx_gain_loss";

    internal static string Describe(string role) => role.ToUpperInvariant();
}

internal static class JournalStatuses
{
    internal const string Draft = "draft";
    internal const string Posted = "posted";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Draft,
        Posted
    };
}

internal static class JournalDimensions
{
    internal const string PartnerId = "partnerId";
}

internal static class ManualJournalAccounts
{
    private static readonly IReadOnlySet<string> RestrictedControlKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        ControlRoles.Ar,
        ControlRoles.Ap,
        ControlRoles.Inventory,
        ControlRoles.Wip,
        ControlRoles.GrIr,
        ControlRoles.ProductionVariance
    };

    internal static bool IsRestricted(Account account) =>
        account.IsControl
        && !string.IsNullOrWhiteSpace(account.ControlKind)
        && RestrictedControlKinds.Contains(account.ControlKind.Trim().ToLowerInvariant());
}

internal static class AccountingRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The accounting module requires an active request.");

        return context.User.Session();
    }

    internal static string CorrelationId(HttpContext? context) =>
        context?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class AccountingRequest
{
    internal readonly record struct JournalCursor(DateTimeOffset CreatedAt, Guid Id);

    internal static Guid RequireLegalEntityId(Guid? legalEntityId)
    {
        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "legalEntityId is required.", "legalEntityId", "Required.");
        }

        return entity;
    }

    internal static string? ValidateOptionalStatus(
        string? status,
        IReadOnlySet<string> allowed,
        string message,
        string allowedDescription)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return null;
        }

        var normalized = status.Trim();

        if (!allowed.Contains(normalized))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, message, "status", allowedDescription);
        }

        return normalized;
    }

    internal static PageMetaView JournalPageMeta<T>(
        IReadOnlyList<T> rows,
        bool hasMore,
        Func<T, DateTimeOffset> timestampSelector,
        Func<T, Guid> idSelector) =>
        new(
            hasMore && rows.Count > 0
                ? EncodeJournalCursor(timestampSelector(rows[^1]), idSelector(rows[^1]))
                : null,
            hasMore);

    internal static JournalCursor? JournalCursorValue(HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            var text = Encoding.UTF8.GetString(CursorCodec.Decode(raw));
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
            throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
        }
    }

    internal static string EncodeJournalCursor(DateTimeOffset createdAt, Guid id) =>
        CursorCodec.Encode(Encoding.UTF8.GetBytes($"{createdAt.UtcTicks}:{id:N}"));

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
            var text = Encoding.UTF8.GetString(CursorCodec.Decode(raw));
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
            throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
        }
    }

    internal static string EncodePeriodCursor(int year, int month, Guid id) =>
        CursorCodec.Encode(Encoding.UTF8.GetBytes($"{year:D4}{month:D2}:{id:N}"));

}

internal static class AccountingFormat
{

    internal static string Currency(string? value, string field)
    {
        var currency = (value ?? "").Trim().ToUpperInvariant();

        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be a three-letter currency code.",
                field,
                "Three-letter ISO 4217 code.");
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
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A monetary amount is required.",
                $"{field}.amount",
                "A decimal amount is required.");
        }

        if (amount < 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                "A journal line carries a non-negative amount.",
                $"{field}.amount",
                "Non-negative.");
        }

        return Amounts.RoundMoney(amount);
    }

    internal static decimal ParseSignedAmount(MoneyPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Amount)
            || !decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A monetary amount is required.",
                $"{field}.amount",
                "A decimal amount is required.");
        }

        return Amounts.RoundMoney(amount);
    }

    internal static string ParseCurrency(MoneyPayload payload, string field)
    {
        var currency = (payload.Currency ?? "").Trim().ToUpperInvariant();

        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be a three-letter currency code.",
                $"{field}.currency",
                "Three-letter ISO 4217 code.");
        }

        return currency;
    }

    internal static void EnsureBaseCurrency(string currency, string baseCurrency)
    {
        if (!string.Equals(currency, baseCurrency, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                $"The posting currency {currency} differs from the legal entity base currency {baseCurrency}.",
                "currency",
                baseCurrency);
        }
    }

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


internal static class AccountingReportPeriod
{
    internal static (DateOnly Start, DateOnly End) Require(
        Guid? legalEntityId,
        DateOnly? periodFrom,
        DateOnly? periodTo)
    {
        AccountingRequest.RequireLegalEntityId(legalEntityId);

        if (periodFrom is not { } start || periodTo is not { } end)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "periodFrom and periodTo are required together.",
                new Dictionary<string, string>
                {
                    ["periodFrom"] = periodFrom is null ? "Required." : "Required with periodTo.",
                    ["periodTo"] = periodTo is null ? "Required." : "Required with periodFrom."
                });
        }

        if (end < start)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "periodTo may not precede periodFrom.", "periodTo", "On or after periodFrom.");
        }

        if (end > start.AddYears(1).AddDays(-1))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The period may not span more than one fiscal year.", "periodTo", "Within one fiscal year of periodFrom.");
        }

        return (start, end);
    }
}
