using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Sales;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ContractCreditExposure = ManufacturingWorks.Contracts.Accounting.CreditExposure;
using ContractCustomerInvoiceRequest = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest;
using ContractCustomerInvoiceResult = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceResult;
using ContractICreditExposureReader = ManufacturingWorks.Contracts.Accounting.ICreditExposureReader;
using ContractICustomerInvoicing = ManufacturingWorks.Contracts.Accounting.ICustomerInvoicing;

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
        var settings = await customerCreditSettings.Get(customerId, legalEntityId, cancellationToken);

        var exposure = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.CustomerId == customerId
                && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid))
            .SumAsync(x => (decimal?)x.OpenAmount, cancellationToken) ?? 0m;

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
            entity.BaseCurrency,
            settings is { IsActive: false });
    }
}
