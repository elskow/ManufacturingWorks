using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class BankStatementsEndpoints
{
    internal static async Task<IResult> Close(
        Guid bankStatementId,
        AccountingDbContext database,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.SubledgerManage);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var statement = await Subledger.LockBankStatementAsync(database, tenantId, bankStatementId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No bank statement matches the identifier.");

        var lines = await database.BankStatementLines
            .Where(x => x.TenantId == tenantId && x.BankStatementId == statement.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (statement.Status == SubledgerStatuses.Closed)
        {
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(View(statement, lines));
        }

        request.RequireVersion(statement.Version);

        if (lines.Count == 0 || lines.Any(x => x.MatchedDocumentId is null || !x.Reconciled))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_BANK_STATEMENT_OPEN_LINES,
                "Every bank statement line must be matched before the statement closes.",
                new Dictionary<string, string>
                {
                    ["unmatchedLineCount"] = lines.Count(x => x.MatchedDocumentId is null || !x.Reconciled)
                        .ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
        }

        var matchedTotal = Amounts.RoundMoney(lines.Sum(x => SignedAmount(x.Direction, x.Amount)));
        var difference = Amounts.RoundMoney(
            statement.ClosingBalance - (statement.OpeningBalance + matchedTotal));

        if (difference != 0m)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_RECONCILIATION_DIFFERENCE,
                "The statement closing balance differs from its opening balance plus matched movement.",
                new Dictionary<string, string>
                {
                    ["difference"] = difference.ToString("0.0000"),
                    ["matchedTotal"] = matchedTotal.ToString("0.0000"),
                });
        }

        var closed = statement with
        {
            Status = SubledgerStatuses.Closed,
            MatchedTotal = matchedTotal,
            Difference = difference,
            ClosedAt = now,
            ClosedByUserId = session.UserId,
            Version = statement.Version + 1,
        };

        database.Entry(statement).CurrentValues.SetValues(closed);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "BankStatementClosed",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = statement.LegalEntityId,
                    bankStatementId = statement.Id,
                    statement.BankAccountCode,
                    matchedTotal,
                    difference,
                    closedBy = session.UserId,
                    closedAt = now,
                    occurredAt = now,
                },
                now,
                httpContext.TraceIdentifier));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The bank statement changed while the request was processed.");
        }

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
                    closedBy = session.UserId,
                    closedAt = now,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(closed.Version);
        return Results.Ok(View(closed, lines));
    }
}
