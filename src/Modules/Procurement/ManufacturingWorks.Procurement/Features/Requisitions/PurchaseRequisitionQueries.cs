using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseRequisitionQueries
{
    internal static Task<PurchaseRequisition?> FindAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        CancellationToken cancellationToken) =>
        database.PurchaseRequisitions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == requisitionId,
                cancellationToken);

    internal static async Task<PurchaseRequisition?> LockAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM procurement.purchase_requisitions
            WHERE tenant_id = {tenantId} AND id = {requisitionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.PurchaseRequisitions
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == requisitionId,
                cancellationToken);
    }

    internal static Task<List<PurchaseRequisitionLine>> LinesAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        CancellationToken cancellationToken) =>
        database.PurchaseRequisitionLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PurchaseRequisitionId == requisitionId)
            .OrderBy(x => x.LineNumber)
            .ToListAsync(cancellationToken);

    internal static PurchaseRequisitionView View(
        PurchaseRequisition requisition,
        IEnumerable<PurchaseRequisitionLine> lines) => new(
        requisition.Id,
        requisition.Version,
        requisition.DocumentNumber,
        requisition.LegalEntityId,
        requisition.DepartmentId,
        requisition.RequesterId,
        requisition.Status,
        requisition.RequiredDate,
        requisition.Source,
        requisition.PeggedDemandRef,
        Format.Money(requisition.EstimatedTotal, requisition.Currency),
        requisition.ApprovalInstanceId,
        requisition.ApprovalInstanceNumber,
        requisition.RejectionReason,
        requisition.CreatedAt,
        requisition.UpdatedAt,
        lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new PurchaseRequisitionLineView(
                line.Id,
                line.LineNumber,
                line.ItemId,
                Format.Quantity(line.Quantity, line.Uom),
                Format.Money(line.EstimatedUnitPrice, line.Currency),
                line.NeedDate,
                line.PeggedDemandRef))
            .ToList());

    internal static async Task<PurchaseRequisitionView> ViewAsync(
        ProcurementDbContext database,
        Guid tenantId,
        Guid requisitionId,
        CancellationToken cancellationToken)
    {
        var requisition = await FindAsync(database, tenantId, requisitionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No purchase requisition matches the identifier.");

        var lines = await LinesAsync(database, tenantId, requisitionId, cancellationToken);
        return View(requisition, lines);
    }
}
