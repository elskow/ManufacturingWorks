using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class BankStatementsEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        BankStatementCreateRequest body,
        CancellationToken cancellationToken)
    {
        var (statement, lines) = await CreateCoreAsync(
            database,
            scopeAuthorizer,
            legalEntities,
            auditTrail,
            principal,
            httpContext,
            body,
            cancellationToken);

        return Results.Created(
            $"/api/v1/bank-statements/{statement.Id}",
            View(statement, lines));
    }

    internal static async Task<(BankStatement Statement, List<BankStatementLine> Lines)> CreateCoreAsync(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        BankStatementCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");
        AccountingFormat.EnsureBaseCurrency(currency, entity.BaseCurrency);

        var bankAccountCode = Subledger.RequiredText(body.BankAccountCode, "bankAccountCode", 32);
        var openingBalance = AccountingFormat.ParseSignedAmount(body.OpeningBalance, "openingBalance");
        var closingBalance = AccountingFormat.ParseSignedAmount(body.ClosingBalance, "closingBalance");

        Subledger.EnsureAmountCurrency(body.OpeningBalance, currency, "openingBalance");
        Subledger.EnsureAmountCurrency(body.ClosingBalance, currency, "closingBalance");

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A bank statement requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var statementId = Guid.NewGuid();
        var lines = new List<BankStatementLine>(body.Lines.Count);

        for (var index = 0; index < body.Lines.Count; index++)
        {
            var line = body.Lines[index] ?? throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A bank statement line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            Subledger.EnsureDate(line.ValueDate, $"lines[{index}].valueDate");

            var direction = (line.Direction ?? "").Trim().ToLowerInvariant();

            if (!BankDirections.All.Contains(direction))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A bank statement line direction must be in or out.",
                    new Dictionary<string, string> { [$"lines[{index}].direction"] = "in or out." });
            }

            var amount = AccountingFormat.ParseAmount(line.Amount, $"lines[{index}].amount");
            Subledger.EnsureAmountCurrency(line.Amount, currency, $"lines[{index}].amount");

            if (amount <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_AMOUNT_SIGN_INVALID,
                    "A bank statement line requires a positive amount.",
                    new Dictionary<string, string> { [$"lines[{index}].amount"] = "Greater than zero." });
            }

            var reference = string.IsNullOrWhiteSpace(line.Reference) ? null : line.Reference.Trim();

            if (reference is { Length: > 140 })
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A bank statement line reference may not exceed 140 characters.",
                    new Dictionary<string, string> { [$"lines[{index}].reference"] = "At most 140 characters." });
            }

            lines.Add(new BankStatementLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BankStatementId = statementId,
                LineNo = index + 1,
                ValueDate = line.ValueDate,
                Direction = direction,
                Amount = amount,
                Reference = reference,
                Reconciled = false,
            });
        }

        var statement = new BankStatement
        {
            Id = statementId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            BankAccountCode = bankAccountCode,
            Currency = currency,
            OpeningBalance = openingBalance,
            ClosingBalance = closingBalance,
            Status = SubledgerStatuses.Open,
            MatchedTotal = 0m,
            Difference = Amounts.RoundMoney(closingBalance),
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        database.BankStatements.Add(statement);
        database.BankStatementLines.AddRange(lines);

        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.bank_statement.import",
                "BankStatement",
                statement.Id,
                statement.LegalEntityId,
                null,
                new
                {
                    statement.BankAccountCode,
                    statement.Currency,
                    statement.OpeningBalance,
                    statement.ClosingBalance,
                    statement.Difference,
                    lineCount = lines.Count,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(statement.Version);
        return (statement, lines);
    }

    internal static BankStatementView StatementView(
        BankStatement statement,
        IReadOnlyList<BankStatementLine> lines) =>
        View(statement, lines);
}
