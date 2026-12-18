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
    internal static async Task<IResult> Comparison(
        Guid rfqId,
        ProcurementDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var rfq = await RfqQueries.FindAsync(database, tenantId, rfqId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No RFQ matches the identifier.");

        await scopeAuthorizer.Demand(ProcurementPermissions.Read, rfq.LegalEntityId, cancellationToken);

        var entity = await legalEntities.Get(rfq.LegalEntityId, cancellationToken);
        var lines = await RfqQueries.LinesAsync(database, tenantId, rfq.Id, cancellationToken);

        var quotations = await database.SupplierQuotations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.RfqId == rfq.Id)
            .ToListAsync(cancellationToken);

        var quotationIds = quotations.Select(x => x.Id).ToList();

        var quotationLines = quotationIds.Count == 0
            ? []
            : await database.SupplierQuotationLines
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && quotationIds.Contains(x.SupplierQuotationId))
                .ToListAsync(cancellationToken);

        var quotationById = quotations.ToDictionary(x => x.Id);
        var result = new List<QuotationComparisonLineView>(lines.Count);

        foreach (var line in lines)
        {
            var candidates = quotationLines
                .Where(x => x.RfqLineId == line.Id && quotationById.ContainsKey(x.SupplierQuotationId))
                .Select(x => new
                {
                    Quotation = quotationById[x.SupplierQuotationId],
                    Line = x,
                    Eligible = string.Equals(x.Currency, entity.BaseCurrency, StringComparison.OrdinalIgnoreCase),
                })
                .ToList();

            var ranked = candidates
                .Where(x => x.Eligible)
                .OrderBy(x => x.Line.DeliveryDate)
                .ThenBy(x => x.Line.UnitPrice)
                .ThenBy(x => x.Line.PaymentTermsCode ?? "")
                .ThenBy(x => x.Quotation.SupplierId)
                .Select((x, index) => new QuotationRankingView(
                    x.Quotation.Id,
                    x.Quotation.SupplierId,
                    Format.Money(x.Line.UnitPrice, x.Line.Currency),
                    x.Line.Uom,
                    x.Line.DeliveryDate,
                    x.Line.PaymentTermsCode,
                    index + 1,
                    true,
                    null))
                .ToList();

            ranked.AddRange(candidates
                .Where(x => !x.Eligible)
                .OrderBy(x => x.Quotation.SupplierId)
                .Select(x => new QuotationRankingView(
                    x.Quotation.Id,
                    x.Quotation.SupplierId,
                    Format.Money(x.Line.UnitPrice, x.Line.Currency),
                    x.Line.Uom,
                    x.Line.DeliveryDate,
                    x.Line.PaymentTermsCode,
                    null,
                    false,
                    "ACCOUNTING_CURRENCY_UNSUPPORTED")));

            result.Add(new QuotationComparisonLineView(
                line.Id,
                line.ItemId,
                Format.Quantity(line.Quantity, line.Uom),
                ranked));
        }

        return Results.Ok(new QuotationComparisonView(rfq.Id, DateTimeOffset.UtcNow, result));
    }

}
