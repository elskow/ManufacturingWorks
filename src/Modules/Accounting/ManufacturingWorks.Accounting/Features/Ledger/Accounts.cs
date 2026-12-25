
namespace ManufacturingWorks.Accounting;

internal sealed record AccountCreateRequest(
    string? Code, string? Name, Guid LegalEntityId, string? Type, string? NormalBalance, string? ControlRole);

internal sealed record AccountUpdateRequest(string? Name, string? ControlRole, bool? Active);

internal static partial class AccountsEndpoints
{
    private const string ControlRoleDescription = "inventory, wip, production_variance, ap, ar, tax, tax_output, tax_input, revenue, expense, gr_ir, bank, or fx_gain_loss.";

    private static AccountView View(Account account) => new(
        account.Id,
        account.Code,
        account.Name,
        account.LegalEntityId,
        account.AccountType,
        account.NormalBalance,
        account.ControlKind,
        account.IsActive,
        account.Version);
}
