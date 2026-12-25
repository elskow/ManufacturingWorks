using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class BankStatementsEndpoints
{
    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var entity = AccountingRequest.RequireLegalEntityId(legalEntityId);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.BankStatements
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (AccountingRequest.ValidateOptionalStatus(
                status,
                SubledgerStatuses.BankStatement,
                "status is not a bank statement status.",
                "open or closed.") is { } normalized)
        {
            query = query.Where(x => x.Status == normalized);
        }

        var (rows, page) = await SubledgerQueries.PageByCreatedAtAsync(query, request, cancellationToken);

        var lines = await LinesAsync(database, tenantId, rows.Select(x => x.Id).ToList(), cancellationToken);
        var views = rows
            .Select(statement => View(statement, lines.GetValueOrDefault(statement.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<BankStatementView>(views, page));
    }
}
