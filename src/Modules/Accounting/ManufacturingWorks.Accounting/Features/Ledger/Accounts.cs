using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record AccountCreateRequest(
    string? Code,
    string? Name,
    Guid LegalEntityId,
    string? Type,
    string? NormalBalance,
    string? ControlRole);

internal sealed record AccountUpdateRequest(string? Name, string? ControlRole, bool? Active);

internal static partial class AccountsEndpoints
{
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
