using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class BankStatementsEndpoints
{
    internal static async Task<IResult> Close(
        Guid bankStatementId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail, ClaimsPrincipal principal, HttpRequest request, HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var statement = await Subledger.LockBankStatementAsync(database, tenantId, bankStatementId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No bank statement matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, statement.LegalEntityId, cancellationToken);

        var lines = await StatementLinesAsync(database, tenantId, statement.Id, cancellationToken);

        if (statement.Status == SubledgerStatuses.Closed)
        {
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(View(statement, lines));
        }

        request.RequireVersion(statement.Version);

        if (lines.Count == 0)
            throw new Rejection(RejectionCodes.ACCOUNTING_BANK_STATEMENT_OPEN_LINES, "The bank statement carries no lines.");

        var matchedTotal = Amounts.RoundMoney(lines
            .Where(x => x.MatchedDocumentId is not null && x.Reconciled)
            .Sum(x => SignedAmount(x.Direction, x.Amount)));
        var difference = Amounts.RoundMoney(statement.ClosingBalance - matchedTotal);
        var unmatchedLineCount = lines.Count(x => x.MatchedDocumentId is null || !x.Reconciled);

        if (difference != 0m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_RECONCILIATION_DIFFERENCE,
                "The statement closing balance differs from its matched line total.",
                new Dictionary<string, string>
                {
                    ["difference"] = difference.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["matchedTotal"] = matchedTotal.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["unmatchedLineCount"] = unmatchedLineCount.ToString(CultureInfo.InvariantCulture)
                });
        }

        var closed = statement with
        {
            Status = SubledgerStatuses.Closed,
            MatchedTotal = matchedTotal,
            Difference = difference,
            ClosedAt = now,
            ClosedByUserId = session.UserId,
            Version = statement.Version + 1
        };

        database.Entry(statement).CurrentValues.SetValues(closed);

        AddClosedOutbox(
            database, tenantId, statement, matchedTotal, difference, unmatchedLineCount,
            session.UserId, now, httpContext.TraceIdentifier);

        await Subledger.CommitAsync(database, transaction, "The bank statement changed while the request was processed.", cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.bank_statement.close",
                "BankStatement",
                statement.Id,
                statement.LegalEntityId,
                new { status = SubledgerStatuses.Open },
                new
                {
                    status = SubledgerStatuses.Closed,
                    matchedTotal,
                    difference,
                    unmatchedLineCount,
                    closedBy = session.UserId,
                    closedAt = now
                }),
            cancellationToken);

        httpContext.SetVersionHeader(closed.Version);
        return Results.Ok(View(closed, lines));
    }
}
