using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class ChartOfAccountsImportHandler(
    AccountingDbContext database,
    IAuditTrail auditTrail,
    ILegalEntityDirectory legalEntities,
    IScopeAuthorizer scopeAuthorizer) : IBulkImportHandler
{
    private static readonly string[] ImportColumns =
    [
        "legalEntityId",
        "code",
        "name",
        "type",
        "normalBalance",
        "controlRole",
    ];

    private static readonly string[] ImportRequiredColumns =
    [
        "legalEntityId",
        "code",
        "name",
        "type",
        "normalBalance",
    ];

    public string Kind => "accounting.chart_of_accounts";

    public string Title => "Chart of accounts";

    public string Permission => AccountingPermissions.AccountManage;

    public IReadOnlyList<string> Columns => ImportColumns;

    public IReadOnlyList<string> RequiredColumns => ImportRequiredColumns;

    public async Task<IReadOnlyList<ImportIssue>> ValidateAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(context.TenantId, rows, cancellationToken);
        return prepared.Issues;
    }

    public async Task<int> ImportAsync(
        ImportContext context,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(context.TenantId, rows, cancellationToken);

        if (prepared.Issues.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_IMPORT_VALIDATION_FAILED,
                "The chart-of-accounts import has validation issues.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.Accounts.AddRange(prepared.Accounts);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_CODE_DUPLICATE,
                "An account code already exists for the legal entity.");
        }

        await auditTrail.AppendMany(
            prepared.Accounts
                .Select(account => new AuditEntry(
                    "accounting.account.create",
                    "Account",
                    account.Id,
                    account.LegalEntityId,
                    null,
                    new
                    {
                        account.Code,
                        account.Name,
                        account.AccountType,
                        account.NormalBalance,
                        account.ControlKind,
                    }))
                .ToList(),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return prepared.Accounts.Count;
    }

    private async Task<(List<Account> Accounts, List<ImportIssue> Issues)> PrepareAsync(
        Guid tenantId,
        IReadOnlyList<ImportRow> rows,
        CancellationToken cancellationToken)
    {
        var issues = new List<ImportIssue>();
        var candidates = new List<AccountCandidate>();

        foreach (var row in rows)
        {
            try
            {
                candidates.Add(Parse(row));
            }
            catch (Rejection rejection)
            {
                AddIssue(issues, row, rejection, "code");
            }
        }

        var seen = new HashSet<(Guid LegalEntityId, string Code)>();
        var unique = new List<AccountCandidate>();

        foreach (var candidate in candidates)
        {
            if (!seen.Add((candidate.LegalEntityId, candidate.Code)))
            {
                AddIssue(
                    issues,
                    candidate.Row,
                    "code",
                    RejectionCodes.ACCOUNTING_ACCOUNT_CODE_DUPLICATE,
                    $"Account code {candidate.Code} repeats for this legal entity in the file.");
                continue;
            }

            unique.Add(candidate);
        }

        var entityErrors = new Dictionary<Guid, Rejection>();
        var entityIds = unique.Select(candidate => candidate.LegalEntityId).Distinct().ToArray();

        foreach (var entityId in entityIds)
        {
            try
            {
                await scopeAuthorizer.Demand(AccountingPermissions.AccountManage, entityId, cancellationToken);
                var entity = await legalEntities.GetForTenant(tenantId, entityId, cancellationToken);

                if (!entity.IsActive)
                {
                    throw new Rejection(
                        RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE,
                        "The legal entity is inactive.");
                }
            }
            catch (Rejection rejection)
            {
                entityErrors[entityId] = rejection;
            }
        }

        var activeEntityIds = entityIds.Where(id => !entityErrors.ContainsKey(id)).ToArray();
        var codes = unique.Select(candidate => candidate.Code).Distinct(StringComparer.Ordinal).ToArray();
        var existing = activeEntityIds.Length == 0 || codes.Length == 0
            ? new HashSet<(Guid LegalEntityId, string Code)>()
            : (await database.Accounts
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && activeEntityIds.Contains(x.LegalEntityId)
                    && codes.Contains(x.Code))
                .Select(x => new { x.LegalEntityId, x.Code })
                .ToListAsync(cancellationToken))
                .Select(x => (x.LegalEntityId, x.Code))
                .ToHashSet();

        var now = DateTimeOffset.UtcNow;
        var accounts = new List<Account>();

        foreach (var candidate in unique)
        {
            if (entityErrors.TryGetValue(candidate.LegalEntityId, out var entityError))
            {
                AddIssue(issues, candidate.Row, entityError, "legalEntityId");
                continue;
            }

            if (existing.Contains((candidate.LegalEntityId, candidate.Code)))
            {
                AddIssue(
                    issues,
                    candidate.Row,
                    "code",
                    RejectionCodes.ACCOUNTING_ACCOUNT_CODE_DUPLICATE,
                    $"Account code {candidate.Code} already exists for this legal entity.");
                continue;
            }

            accounts.Add(new Account
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = candidate.LegalEntityId,
                Version = 1,
                Code = candidate.Code,
                Name = candidate.Name,
                AccountType = candidate.Type,
                NormalBalance = candidate.NormalBalance,
                IsControl = candidate.ControlRole is not null,
                ControlKind = candidate.ControlRole,
                IsActive = true,
                CreatedAt = now,
            });
        }

        return (accounts, issues);
    }

    private static AccountCandidate Parse(ImportRow row)
    {
        var legalEntityId = ImportParsing.RequiredGuid(row.Value("legalEntityId"), "legalEntityId");
        var code = ImportParsing.RequiredText(row.Value("code"), "code", 32).ToUpperInvariant();
        var name = ImportParsing.RequiredText(row.Value("name"), "name", 128);
        var type = ImportParsing.RequiredText(row.Value("type"), "type", 16).ToLowerInvariant();

        if (!AccountTypes.All.Contains(type))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ACCOUNT_TYPE_INVALID,
                "The account type must be asset, liability, equity, revenue, or expense.",
                new Dictionary<string, string> { ["type"] = "One of asset, liability, equity, revenue, expense." });
        }

        var normalBalance = ImportParsing.RequiredText(row.Value("normalBalance"), "normalBalance", 8)
            .ToLowerInvariant();

        if (!NormalBalances.All.Contains(normalBalance))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_NORMAL_BALANCE_INVALID,
                "The normal balance must be debit or credit.",
                new Dictionary<string, string> { ["normalBalance"] = "debit or credit." });
        }

        var expectedNormalBalance = type is AccountTypes.Asset or AccountTypes.Expense
            ? NormalBalances.Debit
            : NormalBalances.Credit;

        if (!string.Equals(normalBalance, expectedNormalBalance, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_NORMAL_BALANCE_INVALID,
                $"An {type} account requires a {expectedNormalBalance} normal balance.",
                new Dictionary<string, string> { ["normalBalance"] = expectedNormalBalance });
        }

        var controlRole = ImportParsing.OptionalText(row.Value("controlRole"), "controlRole", 32)?.ToLowerInvariant();

        if (controlRole is not null && !ControlKinds.All.Contains(controlRole))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CONTROL_ROLE_INVALID,
                "The control role is not a configured control kind.",
                new Dictionary<string, string>
                {
                    ["controlRole"] = "inventory, wip, production_variance, ap, ar, tax, tax_output, tax_input, revenue, expense, gr_ir, bank, or fx_gain_loss.",
                });
        }

        return new AccountCandidate(
            row,
            legalEntityId,
            code,
            name,
            type,
            normalBalance,
            controlRole);
    }

    private static void AddIssue(
        List<ImportIssue> issues,
        ImportRow row,
        Rejection rejection,
        string fallbackField)
    {
        var field = rejection.Fields?.Keys.FirstOrDefault();
        issues.Add(new ImportIssue(
            row.RowNumber,
            string.IsNullOrWhiteSpace(field) ? fallbackField : field,
            rejection.Code,
            rejection.Message));
    }

    private static void AddIssue(
        List<ImportIssue> issues,
        ImportRow row,
        string field,
        string code,
        string message) =>
        issues.Add(new ImportIssue(row.RowNumber, field, code, message));

    private sealed record AccountCandidate(
        ImportRow Row,
        Guid LegalEntityId,
        string Code,
        string Name,
        string Type,
        string NormalBalance,
        string? ControlRole);
}
