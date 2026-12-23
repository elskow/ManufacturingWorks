using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using ContractCreditExposure = ManufacturingWorks.Contracts.Accounting.CreditExposure;
using ContractICreditExposureReader = ManufacturingWorks.Contracts.Accounting.ICreditExposureReader;

namespace ManufacturingWorks.Accounting;

public sealed class CreditExposureReader(
    AccountingDbContext database,
    ILegalEntityDirectory legalEntities,
    ICustomerCreditSettings customerCreditSettings,
    ISalesOrderCommitmentReader salesOrderCommitments) : ContractICreditExposureReader
{
    public async Task<ContractCreditExposure> Get(
        Guid tenantId,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
        {
            throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "Credit exposure requires a tenant identifier.");
        }

        var entity = await legalEntities.Get(legalEntityId, cancellationToken);
        var settings = await customerCreditSettings.Get(tenantId, customerId, legalEntityId, cancellationToken);
        var baseCurrency = entity.BaseCurrency;

        var invoices = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.CustomerId == customerId
                && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid)
                && x.OpenAmount > 0m)
            .Select(x => new { x.OpenAmount, x.Currency, x.JournalEntryId })
            .ToListAsync(cancellationToken);
        var journalIds = invoices
            .Where(x => x.JournalEntryId is not null)
            .Select(x => x.JournalEntryId!.Value)
            .Distinct()
            .ToList();
        var journals = journalIds.Count == 0
            ? new Dictionary<Guid, JournalEntry>()
            : await database.JournalEntries
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && journalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, cancellationToken);

        var exposure = 0m;

        foreach (var invoice in invoices)
        {
            var rate = 1m;

            if (!string.Equals(invoice.Currency, baseCurrency, StringComparison.OrdinalIgnoreCase))
            {
                if (invoice.JournalEntryId is not { } journalId
                    || !journals.TryGetValue(journalId, out var journal)
                    || journal.LegalEntityId != legalEntityId
                    || journal.Status != JournalStatuses.Posted
                    || journal.ExchangeRate <= 0m)
                {
                    throw new Rejection(
                        RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                        "Credit exposure could not convert an open customer invoice through its posted journal entry.",
                        new Dictionary<string, string>
                        {
                            ["journalEntryId"] = invoice.JournalEntryId?.ToString() ?? "",
                            ["currency"] = baseCurrency,
                        });
                }

                rate = journal.ExchangeRate;
            }

            exposure += Amounts.ConvertCurrency(invoice.OpenAmount, rate);
        }

        var committed = await salesOrderCommitments.GetConfirmedCommitment(
            tenantId,
            customerId,
            legalEntityId,
            cancellationToken);

        exposure = Amounts.RoundMoney(exposure + committed);

        var creditLimit = settings?.CreditLimit is { } profileLimit
            ? Amounts.RoundMoney(Math.Max(0m, profileLimit))
            : 0m;

        return new ContractCreditExposure(
            Amounts.RoundMoney(exposure),
            creditLimit,
            baseCurrency,
            settings is { IsActive: false });
    }
}
