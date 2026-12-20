using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ManufacturingWorks.Accounting;

internal static class FinancialNumbering
{
    internal static async Task<DocumentNumber> AllocateAsync(
        AccountingDbContext database,
        IDocumentNumbering numbering,
        DocumentNumberRequest request,
        CancellationToken cancellationToken) =>
        database.Database.CurrentTransaction is { } transaction
            ? await numbering.AllocateWithinTransaction(
                request,
                database.Database.GetDbConnection(),
                transaction.GetDbTransaction(),
                cancellationToken)
            : await numbering.Allocate(request, cancellationToken);
}
