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
    ISalesOrderCommitmentReader salesOrderCommitments,
    IHttpContextAccessor httpContextAccessor,
    IConfiguration configuration) : ContractICreditExposureReader
{
    public async Task<ContractCreditExposure> Get(
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "Credit exposure requires an active request.");

        var session = context.User.Session();
        var tenantId = session.RequiredTenantId;
        var entity = await legalEntities.Get(legalEntityId, cancellationToken);
        var settings = await customerCreditSettings.Get(customerId, legalEntityId, cancellationToken);

        var exposure = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.CustomerId == customerId
                && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid))
            .SumAsync(x => (decimal?)x.OpenAmount, cancellationToken) ?? 0m;

        var credited = await database.CustomerCreditNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.CustomerId == customerId
                && x.Status == SubledgerStatuses.Posted)
            .SumAsync(x => (decimal?)x.GrossAmount, cancellationToken) ?? 0m;

        var committed = await salesOrderCommitments.GetConfirmedCommitment(
            tenantId,
            customerId,
            legalEntityId,
            cancellationToken);

        exposure = Amounts.RoundMoney(exposure - credited + committed);

        var creditLimit = settings?.CreditLimit is { } profileLimit && profileLimit > 0m
            ? Amounts.RoundMoney(profileLimit)
            : ConfiguredCreditLimit(configuration);

        return new ContractCreditExposure(
            Amounts.RoundMoney(exposure),
            creditLimit,
            entity.BaseCurrency,
            settings is { IsActive: false });
    }

    private static decimal ConfiguredCreditLimit(IConfiguration configuration)
    {
        var raw = configuration["Accounting:DefaultCreditLimit"];

        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var limit) || limit <= 0m)
        {
            return 999_999_999_999_999m;
        }

        return Amounts.RoundMoney(limit);
    }
}
