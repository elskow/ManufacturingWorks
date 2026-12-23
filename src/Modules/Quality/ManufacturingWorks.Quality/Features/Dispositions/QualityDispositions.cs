using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static class QualityDispositions
{
    internal static DispositionView View(Disposition disposition) => new(
        disposition.Id,
        disposition.NonconformanceId,
        disposition.InspectionId,
        disposition.Decision,
        Format.Quantity(disposition.Quantity, disposition.Uom),
        disposition.TargetStatus,
        disposition.DecidedByUserId,
        disposition.DecidedAt,
        MovementReferences(disposition),
        disposition.ReworkProductionOrderId,
        disposition.ReworkProductionOrderNumber);

    internal static IReadOnlyList<DocumentRefView> MovementReferences(Disposition disposition)
    {
        var references = new List<DocumentRefView>(2);

        if (disposition.InventoryDispositionId is { } inventoryDisposition)
        {
            references.Add(new DocumentRefView(
                "Inventory",
                "stock_disposition",
                inventoryDisposition,
                disposition.Id.ToString(),
                null));
        }

        if (disposition.InventoryPostingId is { } posting)
        {
            references.Add(new DocumentRefView(
                "Inventory",
                "stock_posting",
                posting,
                disposition.Id.ToString(),
                null));
        }

        return references;
    }
}

