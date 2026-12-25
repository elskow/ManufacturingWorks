using ManufacturingWorks.Contracts.Accounting;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class TenantAccountingProvisioning(AccountingDbContext database) : ITenantAccountingProvisioning
{
    private sealed record SeedAccount(
        string Code,
        string Name,
        string AccountType,
        string NormalBalance,
        string? ControlKind);

    private sealed record SeedRule(
        string EventType,
        string DebitCode,
        string CreditCode,
        string? ControlCode);

    private static readonly SeedAccount[] Accounts =
    [
        new("1010", "Bank", "asset", "debit", "bank"),
        new("1100", "Cash", "asset", "debit", null),
        new("1200", "Accounts Receivable", "asset", "debit", "ar"),
        new("1210", "Goods Received Not Invoiced", "liability", "credit", "gr_ir"),
        new("1300", "Inventory", "asset", "debit", "inventory"),
        new("1310", "Work In Progress", "asset", "debit", "wip"),
        new("2100", "Accounts Payable", "liability", "credit", "ap"),
        new("2200", "VAT Output", "liability", "credit", "tax_output"),
        new("2210", "VAT Input", "asset", "debit", "tax_input"),
        new("4000", "Revenue", "revenue", "credit", "revenue"),
        new("4100", "Operating Expense", "expense", "debit", null),
        new("4101", "Operating Expense Control", "expense", "debit", "expense"),
        new("4900", "Foreign Exchange Gain/Loss", "expense", "debit", "fx_gain_loss"),
        new("5100", "Cost of Goods Sold", "expense", "debit", null),
        new("5200", "Inventory Adjustment", "expense", "debit", null),
        new("5300", "Scrap Expense", "expense", "debit", null),
        new("5400", "Standard Cost Variance", "expense", "debit", null)
    ];

    private static readonly SeedRule[] Rules =
    [
        new("inventory.goods_receipt", "1300", "1210", "1300"),
        new("inventory.goods_receipt_reversal", "1210", "1300", "1300"),
        new("inventory.goods_issue", "5100", "1300", "1300"),
        new("inventory.production_output", "1300", "1310", "1300"),
        new("inventory.production_issue", "1310", "1300", "1300"),
        new("inventory.sales_return_receipt", "1300", "5100", "1300"),
        new("inventory.adjustment_gain", "1300", "5200", "1300"),
        new("inventory.adjustment_loss", "5200", "1300", "1300"),
        new("inventory.scrap", "5300", "1300", "1300"),
        new("inventory.purchase_price_variance_loss", "5400", "1210", "1210"),
        new("inventory.purchase_price_variance_gain", "1210", "5400", "1210"),
        new("inventory.standard_cost_revaluation_loss", "5400", "1300", "1300"),
        new("inventory.standard_cost_revaluation_gain", "1300", "5400", "1300"),
        new("manufacturing.wip_variance_loss", "5200", "1310", "1310"),
        new("manufacturing.wip_variance_gain", "1310", "5200", "1310"),
        new("manufacturing.wip_absorption", "1310", "4101", "1310")
    ];

    public async Task Provision(TenantAccountingProvisionRequest request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || request.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PROVISION_INVALID,
                "Accounting provisioning requires a tenant and a legal entity.");
        }

        var currency = (request.BaseCurrency ?? "").Trim().ToUpperInvariant();

        if (currency.Length != 3)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PROVISION_INVALID,
                "Accounting provisioning requires a three-letter base currency.",
                new Dictionary<string, string> { ["baseCurrency"] = "Required." });
        }

        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var existingAccounts = await database.Accounts
            .Where(x => x.TenantId == request.TenantId && x.LegalEntityId == request.LegalEntityId)
            .ToDictionaryAsync(x => x.Code, StringComparer.Ordinal, cancellationToken);

        foreach (var seed in Accounts)
        {
            if (existingAccounts.ContainsKey(seed.Code))
            {
                continue;
            }

            var account = new Account
            {
                Id = Guid.NewGuid(),
                TenantId = request.TenantId,
                LegalEntityId = request.LegalEntityId,
                Version = 1,
                Code = seed.Code,
                Name = seed.Name,
                AccountType = seed.AccountType,
                NormalBalance = seed.NormalBalance,
                IsControl = seed.ControlKind is not null,
                ControlKind = seed.ControlKind,
                IsActive = true,
                CreatedAt = now
            };

            database.Accounts.Add(account);
            existingAccounts[seed.Code] = account;
        }

        var activeRules = await database.PostingRules
            .AsNoTracking()
            .Where(x => x.TenantId == request.TenantId
                && x.LegalEntityId == request.LegalEntityId
                && x.IsActive)
            .Select(x => x.EventType)
            .ToListAsync(cancellationToken);
        var activeEvents = activeRules.ToHashSet(StringComparer.Ordinal);

        foreach (var seed in Rules)
        {
            if (activeEvents.Contains(seed.EventType))
            {
                continue;
            }

            var debit = existingAccounts[seed.DebitCode];
            var credit = existingAccounts[seed.CreditCode];
            var control = seed.ControlCode is { } controlCode ? existingAccounts[controlCode] : null;

            database.PostingRules.Add(new PostingRule
            {
                Id = Guid.NewGuid(),
                TenantId = request.TenantId,
                RuleId = Guid.NewGuid(),
                Version = 1,
                LegalEntityId = request.LegalEntityId,
                EventType = seed.EventType,
                DebitAccountId = debit.Id,
                CreditAccountId = credit.Id,
                ControlAccountId = control?.Id,
                EffectiveFrom = now,
                SupersededAt = null,
                IsActive = true
            });
        }

        var existingMonths = await database.FiscalPeriods
            .AsNoTracking()
            .Where(x => x.TenantId == request.TenantId
                && x.LegalEntityId == request.LegalEntityId
                && x.Year == request.ProvisionDate.Year)
            .Select(x => x.Month)
            .ToListAsync(cancellationToken);

        var existingMonthSet = existingMonths.ToHashSet();
        var openPeriodExists = await database.FiscalPeriods
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == request.TenantId
                    && x.LegalEntityId == request.LegalEntityId
                    && x.Status == "open",
                cancellationToken);

        for (var month = 1; month <= 12; month++)
        {
            if (existingMonthSet.Contains(month))
            {
                continue;
            }

            var isOpenMonth = !openPeriodExists && month == request.ProvisionDate.Month;

            database.FiscalPeriods.Add(new FiscalPeriod
            {
                Id = Guid.NewGuid(),
                TenantId = request.TenantId,
                LegalEntityId = request.LegalEntityId,
                Year = request.ProvisionDate.Year,
                Month = month,
                Status = isOpenMonth ? "open" : "closed",
                ClosedAt = month < request.ProvisionDate.Month ? now : null,
                ClosedByUserId = null,
                Version = 1
            });
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
