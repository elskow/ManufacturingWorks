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
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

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
            "inventory" => UiText.T("Inventory"),
            "wip" => UiText.T("Work in progress"),
            "production_variance" => UiText.T("Production variance"),
            "ap" => UiText.T("Accounts payable"),
            "ar" => UiText.T("Accounts receivable"),
            "tax" => UiText.T("Tax"),
            "tax_output" => UiText.T("Tax output"),
            "tax_input" => UiText.T("Tax input"),
            "revenue" => UiText.T("Revenue"),
            "expense" => UiText.T("Expense"),
            "gr_ir" => UiText.T("Goods received / invoice received"),
            "bank" => UiText.T("Bank"),
            var other => Display.Label(other),
        };

    internal static string NormalBalanceFor(string accountType) =>
        accountType is "asset" or "expense" ? "debit" : "credit";

    internal static string AccountTypeLabel(string? type) =>
        type?.Trim().ToLowerInvariant() switch
        {
            "asset" => UiText.T("Asset"),
            "liability" => UiText.T("Liability"),
            "equity" => UiText.T("Equity"),
            "revenue" => UiText.T("Revenue"),
            "expense" => UiText.T("Expense"),
            var other => Display.Label(other ?? ""),
        };

    internal static string NormalBalanceLabel(string? balance) =>
        balance?.Trim().ToLowerInvariant() switch
        {
            "debit" => UiText.T("Debit"),
            "credit" => UiText.T("Credit"),
            var other => Display.Label(other ?? ""),
        };

    internal static string StatusLabel(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            "draft" => UiText.T("Draft"),
            "posted" => UiText.T("Posted"),
            "pending" => UiText.T("Pending"),
            "paid" => UiText.T("Paid"),
            "expired" => UiText.T("Expired"),
            "cancelled" => UiText.T("Cancelled"),
            "failed" => UiText.T("Failed"),
            "open" => UiText.T("Open"),
            "closed" => UiText.T("Closed"),
            "reversed" => UiText.T("Reversed"),
            var other => Display.Label(other ?? ""),
        };

    internal static string ChecklistStatusLabel(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            "clear" => UiText.T("Clear"),
            "reconciled" => UiText.T("Reconciled"),
            "blocked" => UiText.T("Blocked"),
            "attention" => UiText.T("Attention"),
            "mismatch" => UiText.T("Mismatch"),
            "control_account_missing" => UiText.T("Account missing"),
            var other => Display.Label(other ?? ""),
        };

    internal static string ControlKindLabel(string? kind) =>
        kind?.Trim().ToLowerInvariant() switch
        {
            "ap" => "AP",
            "ar" => "AR",
            "inventory" => UiText.T("Inventory"),
            "wip" => "WIP",
            "gr_ir" => "GR/IR",
            var other => other?.ToUpperInvariant() ?? "",
        };

    internal static string PostingEventLabel(string eventType, string? apiLabel = null)
    {
        var resolved = string.IsNullOrWhiteSpace(apiLabel) ? null : UiText.Resolve(apiLabel);
        return resolved ?? Display.Label(eventType.Split('.').Last());
    }

    internal static string PostingEventDescription(string? apiDescription) =>
        string.IsNullOrWhiteSpace(apiDescription) ? "" : UiText.Resolve(apiDescription) ?? apiDescription;

    internal static string PostingEventExample(string? apiExample) =>
        string.IsNullOrWhiteSpace(apiExample) ? "" : UiText.Resolve(apiExample) ?? apiExample;

    internal static string DocumentTypeLabel(string? type) =>
        type?.Trim().ToLowerInvariant() switch
        {
            "manual_journal" => UiText.T("Manual journal"),
            "journal_entry" => UiText.T("Journal entry"),
            "customer_invoice" => UiText.T("Customer invoice"),
            "customer_credit_note" => UiText.T("Customer credit note"),
            "supplier_invoice" => UiText.T("Supplier invoice"),
            "supplier_credit_note" => UiText.T("Supplier credit note"),
            "supplier_debit_note" => UiText.T("Supplier debit note"),
            "supplier_note" => UiText.T("Supplier note"),
            "supplier_payment" => UiText.T("Supplier payment"),
            "customer_receipt" => UiText.T("Customer receipt"),
            "goods_receipt" => UiText.T("Goods receipt"),
            "delivery" => UiText.T("Delivery"),
            "production_order" => UiText.T("Production order"),
            "payment_instruction" => UiText.T("Payment instruction"),
            "tax_invoice" => UiText.T("Tax invoice"),
            var other => Display.Label(other ?? ""),
        };

    internal static string ModuleLabel(string? module) =>
        module?.Trim().ToLowerInvariant() switch
        {
            "accounting" => UiText.T("Accounting"),
            "inventory" => UiText.T("Inventory"),
            "sales" => UiText.T("Sales"),
            "procurement" or "purchasing" => UiText.T("Procurement"),
            "manufacturing" => UiText.T("Manufacturing"),
            "quality" => UiText.T("Quality"),
            "reporting" => UiText.T("Reporting"),
            "platform" => UiText.T("Platform"),
            "other" => UiText.T("Other"),
            var other => Display.Label(other ?? ""),
        };

    internal static string EnvironmentLabel(string? environment) =>
        environment?.Trim().ToLowerInvariant() switch
        {
            "sandbox" => UiText.T("Sandbox"),
            "production" => UiText.T("Production"),
            var other => Display.Label(other ?? ""),
        };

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
