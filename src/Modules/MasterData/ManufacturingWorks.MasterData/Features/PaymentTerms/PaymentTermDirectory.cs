using ManufacturingWorks.Contracts.MasterData;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class PaymentTermDirectory(MasterDataDbContext database) : IPaymentTermsDirectory
{
    public async Task<PaymentTermSnapshot?> Find(
        Guid tenantId,
        string code,
        CancellationToken cancellationToken)
    {
        var normalized = code.Trim().ToUpperInvariant();

        var term = await database.PaymentTerms
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.Code == normalized,
                cancellationToken);

        return term is null
            ? null
            : new PaymentTermSnapshot(term.Id, term.Code, term.NetDays, term.DueDateRule, term.IsActive);
    }
}
