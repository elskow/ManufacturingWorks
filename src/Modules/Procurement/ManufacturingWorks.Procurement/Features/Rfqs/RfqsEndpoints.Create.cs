using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;
internal static partial class RfqsEndpoints
{
    internal static async Task<IResult> Create(
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IBusinessPartnerDirectory partners,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CreateRfqRequest body,
        IUomConverter uomConverter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionManage, body.LegalEntityId, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        ProcurementFormat.EnsureActive(entity);

        var deadline = body.ResponseDeadline.ToUniversalTime();

        if (deadline <= now)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RFQ_DEADLINE_INVALID,
                "A response deadline must lie in the future.",
                new Dictionary<string, string> { ["responseDeadline"] = "Must be in the future." });
        }

        var invited = (body.InvitedSupplierIds ?? []).Distinct().ToArray();

        if (invited.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_RFQ_SUPPLIER_REQUIRED,
                "An RFQ requires at least one invited supplier.",
                new Dictionary<string, string> { ["invitedSupplierIds"] = "At least one supplier." });
        }

        foreach (var supplierId in invited)
        {
            await ProcurementItems.EnsureSupplierAsync(partners, tenantId, supplierId, cancellationToken);
        }

        if (body.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An RFQ requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var converter = uomConverter;
        var requisitionLineIds = body.Lines.Select(x => x.PurchaseRequisitionLineId).Distinct().ToArray();
        var requisitionLines = await database.PurchaseRequisitionLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && requisitionLineIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        var requisitionIds = requisitionLines.Select(x => x.PurchaseRequisitionId).Distinct().ToArray();
        var requisitions = await database.PurchaseRequisitions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && requisitionIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        var requisitionLinesById = requisitionLines.ToDictionary(x => x.Id);
        var requisitionsById = requisitions.ToDictionary(x => x.Id);
        var purchasable = await ProcurementItems.LoadPurchasableAsync(
            items,
            tenantId,
            body.LegalEntityId,
            body.Lines.Select(x => x.ItemId),
            cancellationToken);
        var prepared = new List<RfqLine>(body.Lines.Count);
        var lineNumber = 1;

        foreach (var line in body.Lines)
        {
            if (!requisitionLinesById.TryGetValue(line.PurchaseRequisitionLineId, out var requisitionLine))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                    "The purchase requisition line does not exist.",
                    new Dictionary<string, string> { ["purchaseRequisitionLineId"] = line.PurchaseRequisitionLineId.ToString() });
            }

            if (!requisitionsById.TryGetValue(requisitionLine.PurchaseRequisitionId, out var requisition))
            {
                throw new Rejection(RejectionCodes.PROCUREMENT_SOURCE_REQUIRED, "The purchase requisition no longer exists.");
            }

            if (requisition.LegalEntityId != body.LegalEntityId
                || !string.Equals(requisition.Status, PurchaseRequisitionStatuses.Approved, StringComparison.Ordinal)
                || requisitionLine.ItemId != line.ItemId)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_SOURCE_REQUIRED,
                    "The RFQ line does not come from an approved requisition line of this legal entity.",
                    new Dictionary<string, string> { ["purchaseRequisitionLineId"] = line.PurchaseRequisitionLineId.ToString() });
            }

            var quantity = ProcurementFormat.ParseQuantity(line.Quantity, "lines.quantity");
            var (_, _, baseQuantity) = await purchasable.EnsureAsync(
                converter,
                line.ItemId,
                quantity.Value,
                quantity.Uom,
                cancellationToken);

            prepared.Add(new RfqLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RfqId = Guid.Empty,
                LineNumber = lineNumber++,
                ItemId = line.ItemId,
                Quantity = baseQuantity.Value,
                Uom = baseQuantity.Uom,
                PurchaseRequisitionLineId = requisitionLine.Id,
            });
        }

        var rfqId = Guid.NewGuid();
        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Procurement", "rfq", body.LegalEntityId),
            cancellationToken);
        var rfq = new Rfq
        {
            Id = rfqId,
            TenantId = tenantId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = body.LegalEntityId,
            Status = RfqStatuses.Issued,
            ResponseDeadline = deadline,
            InvitedSupplierIds = invited,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var lines = prepared
            .Select(line => line with { RfqId = rfqId })
            .ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.Rfqs.Add(rfq);
        database.RfqLines.AddRange(lines);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "issued",
                "Rfq",
                rfq.Id,
                rfq.LegalEntityId,
                null,
                new
                {
                    rfq.DocumentNumber,
                    rfq.ResponseDeadline,
                    invitedSupplierIds = invited,
                    lineCount = lines.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(rfq.Version);
        return Results.Created(
            $"/api/v1/rfqs/{rfq.Id}",
            await RfqQueries.ViewAsync(database, tenantId, rfq.Id, cancellationToken));
    }

}
