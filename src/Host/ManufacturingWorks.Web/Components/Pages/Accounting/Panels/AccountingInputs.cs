using System.Globalization;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Accounting.Panels;

internal static class AccountingInputs
{
    internal static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    internal static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static bool TryAmount(string raw, string currency, out string formatted)
    {
        formatted = "";

        if (!TryPositiveMoney(raw, currency, out var value))
        {
            return false;
        }

        formatted = value.ToString("0.0000", CultureInfo.InvariantCulture);
        return true;
    }

    internal static bool TryPositiveAmount(string raw, out decimal value)
    {
        value = 0;

        return !string.IsNullOrWhiteSpace(raw)
            && decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && value > 0;
    }

    internal static bool TryPositiveMoney(string raw, string currency, out decimal value)
    {
        value = 0;

        return Display.TryParseAmountInput(raw, currency, out value) && value > 0;
    }

    internal static bool TrySignedAmount(string raw, string currency, out decimal value) =>
        Display.TryParseAmountInput(raw, currency, out value);

    internal static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = "Required." });

    internal static string ShortId(Guid? id) =>
        id is null ? "—" : id.Value.ToString()[..8];

    internal static string Timestamp(DateTimeOffset? value) =>
        value is null ? "—" : Display.Timestamp(value);

    internal static string Date(DateOnly? value) =>
        value is null ? "—" : value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static string RoleLabel(string? role) =>
        role?.Trim().ToLowerInvariant() switch
        {
            null or "" => "—",
            "inventory" => "Inventory",
            "wip" => "Work in progress",
            "production_variance" => "Production variance",
            "ap" => "Accounts payable",
            "ar" => "Accounts receivable",
            "tax" => "Tax",
            "tax_output" => "Tax output",
            "tax_input" => "Tax input",
            "revenue" => "Revenue",
            "expense" => "Expense",
            "gr_ir" => "Goods received / invoice received",
            "bank" => "Bank",
            var other => Display.Label(other),
        };

    internal static string NormalBalanceFor(string accountType) =>
        accountType is "asset" or "expense" ? "debit" : "credit";

    internal static string? Invalid(ApiProblem? problem, string field) =>
        problem?.Fields.ContainsKey(field) == true ? "true" : null;

    internal static string PartnerLabel(IReadOnlyList<BusinessPartner> partners, Guid partnerId)
    {
        var partner = partners.FirstOrDefault(x => x.Id == partnerId);
        return partner is null ? ShortId(partnerId) : $"{partner.Code} · {partner.Name}";
    }

    internal static string AccountLabel(IReadOnlyList<Account> accounts, string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "—";
        }

        var account = accounts.FirstOrDefault(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase));
        return account is null ? code : $"{account.Code} · {account.Name}";
    }
}
