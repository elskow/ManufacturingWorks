using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class BankStatementsEndpoints
{
    internal static async Task<IResult> Match(
        Guid bankStatementId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        BankStatementMatchRequest? body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var statement = await Subledger.LockBankStatementAsync(database, tenantId, bankStatementId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No bank statement matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, statement.LegalEntityId, cancellationToken);

        if (statement.Status == SubledgerStatuses.Closed)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_BANK_STATEMENT_CLOSED,
                "A closed bank statement cannot be matched again.",
                new Dictionary<string, string> { ["status"] = statement.Status });
        }

        request.RequireVersion(statement.Version);

        var lines = await database.BankStatementLines
            .Where(x => x.TenantId == tenantId && x.BankStatementId == statement.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (lines.Count == 0)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_BANK_STATEMENT_OPEN_LINES, "The bank statement carries no lines.");
        }

        var taken = new HashSet<(string Type, Guid Id)>();

        if (body?.Matches is { Count: > 0 } matches)
        {
            await ApplyExplicitMatchesAsync(
                database,
                tenantId,
                statement,
                lines,
                matches,
                taken,
                cancellationToken);
        }
        else
        {
            await ApplyAutoMatchesAsync(
                database,
                tenantId,
                statement,
                lines,
                taken,
                cancellationToken);
        }

        var matchedTotal = Amounts.RoundMoney(lines
            .Where(x => x.MatchedDocumentId is not null)
            .Sum(x => SignedAmount(x.Direction, x.Amount)));

        var difference = Amounts.RoundMoney(statement.ClosingBalance - matchedTotal);

        var updated = statement with
        {
            MatchedTotal = matchedTotal,
            Difference = difference,
            Version = statement.Version + 1
        };

        database.Entry(statement).CurrentValues.SetValues(updated);

        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "BankStatementMatched",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = statement.LegalEntityId,
                    bankStatementId = statement.Id,
                    matchedLineCount = lines.Count(x => x.MatchedDocumentId is not null),
                    unmatchedLineCount = lines.Count(x => x.MatchedDocumentId is null),
                    matchedTotal,
                    difference,
                    occurredAt = now
                },
                now,
                httpContext.TraceIdentifier));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.bank_statement.match",
                "BankStatement",
                statement.Id,
                statement.LegalEntityId,
                new { matchedTotal = statement.MatchedTotal, statement.Difference },
                new
                {
                    matchedTotal,
                    difference,
                    matchedLineCount = lines.Count(x => x.MatchedDocumentId is not null)
                }),
            cancellationToken);

        httpContext.SetVersionHeader(updated.Version);
        return Results.Ok(View(updated, lines));
    }
}
