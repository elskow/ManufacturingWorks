using ManufacturingWorks.Contracts;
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
    internal static async Task<IResult> RecordQuotation(
        Guid rfqId,
        RecordSupplierQuotationRequest body,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IBusinessPartnerDirectory partners,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        var price = ProcurementFormat.ParseMoney(body.UnitPrice, "unitPrice");
        var uom = Format.Text(body.Uom, "uom", 16, true);

        if (body.DeliveryDate == default)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A delivery date is required.",
                new Dictionary<string, string> { ["deliveryDate"] = "Required." });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var rfq = await RfqQueries.LockAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No RFQ matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.RequisitionManage, rfq.LegalEntityId, cancellationToken);

        var isIssued = string.Equals(rfq.Status, RfqStatuses.Issued, StringComparison.Ordinal);
        var isLate = now > rfq.ResponseDeadline;

        if (!isIssued || isLate)
        {
            if (isIssued && isLate && rfq.InvitedSupplierIds.Contains(body.SupplierId))
            {
                await StoreRejectedLateQuotationAsync(
                    database,
                    partners,
                    auditTrail,
                    tenantId,
                    rfq,
                    body,
                    price,
                    uom,
                    now,
                    cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            throw new Rejection(
                RejectionCodes.PROCUREMENT_RFQ_CLOSED,
                "The RFQ is closed against further quotations.",
                new Dictionary<string, string> { ["rfqId"] = rfqId.ToString() });
        }

        if (!rfq.InvitedSupplierIds.Contains(body.SupplierId))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SUPPLIER_NOT_INVITED,
                "The supplier was not invited to this RFQ.",
                new Dictionary<string, string> { ["supplierId"] = body.SupplierId.ToString() });
        }

        await ProcurementItems.EnsureSupplierAsync(partners, tenantId, body.SupplierId, cancellationToken);

        var rfqLine = await database.RfqLines
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.RfqId == rfq.Id && x.Id == body.RfqLineId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No RFQ line matches the identifier.",
                new Dictionary<string, string> { ["rfqLineId"] = body.RfqLineId.ToString() });

        if (!string.Equals(uom, rfqLine.Uom, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_UOM_MISMATCH,
                $"The quotation is expressed in {uom} but the RFQ line is in {rfqLine.Uom}.",
                new Dictionary<string, string> { ["uom"] = rfqLine.Uom });
        }

        var quotation = await database.SupplierQuotations
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.RfqId == rfq.Id && x.SupplierId == body.SupplierId,
                cancellationToken);

        if (quotation is null)
        {
            quotation = new SupplierQuotation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                RfqId = rfq.Id,
                SupplierId = body.SupplierId,
                Status = "received",
                ReceivedAt = now,
            };

            database.SupplierQuotations.Add(quotation);
        }

        var line = await database.SupplierQuotationLines
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.SupplierQuotationId == quotation.Id
                    && x.RfqLineId == rfqLine.Id,
                cancellationToken);

        if (line is null)
        {
            line = new SupplierQuotationLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                SupplierQuotationId = quotation.Id,
                RfqLineId = rfqLine.Id,
                UnitPrice = price.Amount,
                Currency = price.Currency,
                Uom = uom,
                DeliveryDate = body.DeliveryDate,
                PaymentTermsCode = Format.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            };

            database.SupplierQuotationLines.Add(line);
        }
        else
        {
            database.Entry(line).CurrentValues.SetValues(line with
            {
                UnitPrice = price.Amount,
                Currency = price.Currency,
                DeliveryDate = body.DeliveryDate,
                PaymentTermsCode = Format.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            });
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "quotation_recorded",
                "Rfq",
                rfq.Id,
                rfq.LegalEntityId,
                null,
                new
                {
                    supplierId = body.SupplierId,
                    rfqLineId = rfqLine.Id,
                    price = price.Amount,
                    currency = price.Currency,
                    uom,
                    body.DeliveryDate,
                }),
            cancellationToken);

        return Results.Created(
            $"/api/v1/rfqs/{rfq.Id}/quotations/{line.Id}",
            new SupplierQuotationView(
                line.Id,
                quotation.Id,
                rfq.Id,
                line.RfqLineId,
                quotation.SupplierId,
                Format.Money(line.UnitPrice, line.Currency),
                line.Uom,
                line.DeliveryDate,
                line.PaymentTermsCode,
                quotation.Status,
                quotation.ReceivedAt));
    }

    private static async Task StoreRejectedLateQuotationAsync(
        ProcurementDbContext database,
        IBusinessPartnerDirectory partners,
        IAuditTrail auditTrail,
        Guid tenantId,
        Rfq rfq,
        RecordSupplierQuotationRequest body,
        (decimal Amount, string Currency) price,
        string uom,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existing = await database.SupplierQuotations
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.RfqId == rfq.Id && x.SupplierId == body.SupplierId,
                cancellationToken);

        if (existing is not null && string.Equals(existing.Status, "received", StringComparison.Ordinal))
        {
            return;
        }

        await ProcurementItems.EnsureSupplierAsync(partners, tenantId, body.SupplierId, cancellationToken);

        var rfqLine = await database.RfqLines
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.RfqId == rfq.Id && x.Id == body.RfqLineId,
                cancellationToken);

        if (rfqLine is null)
        {
            return;
        }

        var quotation = existing ?? new SupplierQuotation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RfqId = rfq.Id,
            SupplierId = body.SupplierId,
            Status = "rejected",
            ReceivedAt = now,
        };

        if (existing is null)
        {
            database.SupplierQuotations.Add(quotation);
        }
        else
        {
            database.Entry(existing).CurrentValues.SetValues(quotation with { Status = "rejected", ReceivedAt = now });
            quotation = existing;
        }

        var line = await database.SupplierQuotationLines
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.SupplierQuotationId == quotation.Id
                    && x.RfqLineId == rfqLine.Id,
                cancellationToken);

        if (line is null)
        {
            database.SupplierQuotationLines.Add(new SupplierQuotationLine
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                SupplierQuotationId = quotation.Id,
                RfqLineId = rfqLine.Id,
                UnitPrice = price.Amount,
                Currency = price.Currency,
                Uom = uom,
                DeliveryDate = body.DeliveryDate == default ? DateOnly.FromDateTime(now.UtcDateTime) : body.DeliveryDate,
                PaymentTermsCode = Format.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            });
        }
        else
        {
            database.Entry(line).CurrentValues.SetValues(line with
            {
                UnitPrice = price.Amount,
                Currency = price.Currency,
                Uom = uom,
                DeliveryDate = body.DeliveryDate == default ? DateOnly.FromDateTime(now.UtcDateTime) : body.DeliveryDate,
                PaymentTermsCode = Format.Text(body.PaymentTermsCode, "paymentTermsCode", 32, false),
            });
        }

        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "quotation_rejected_late",
                "Rfq",
                rfq.Id,
                rfq.LegalEntityId,
                null,
                new
                {
                    supplierId = body.SupplierId,
                    rfqLineId = rfqLine.Id,
                    price = price.Amount,
                    currency = price.Currency,
                    uom,
                }),
            cancellationToken);
    }

}
