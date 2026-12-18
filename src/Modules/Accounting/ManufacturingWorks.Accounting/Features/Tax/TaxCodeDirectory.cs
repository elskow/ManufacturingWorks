using ManufacturingWorks.Contracts.Accounting;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class TaxCodeDirectory(AccountingDbContext database) : ITaxCodeDirectory
{
    public async Task<TaxCodeSnapshot?> Find(
        Guid tenantId,
        Guid legalEntityId,
        string code,
        CancellationToken cancellationToken)
    {
        var normalized = code.Trim().ToUpperInvariant();

        var taxCode = await database.TaxCodes
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Code == normalized,
                cancellationToken);

        return taxCode is null
            ? null
            : new TaxCodeSnapshot(
                taxCode.Id,
                taxCode.LegalEntityId,
                taxCode.Code,
                taxCode.Rate,
                taxCode.Kind,
                taxCode.Recoverable,
                taxCode.IsActive,
                taxCode.IsInclusive,
                taxCode.AccountId);
    }
}
