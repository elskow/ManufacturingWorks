using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static async Task<IResult> Create(
        CreateQuotationRequest body,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IItemCatalog items,
        IPriceResolver priceResolver,
        IUomConverter uomConverter,
        ICustomerCreditSettings customerCreditSettings,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        IConfiguration configuration,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        if (body.LegalEntityId == Guid.Empty || body.CustomerId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A legal entity and a customer are required.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = "Required.",
                    ["customerId"] = "Required.",
                });
        }

        await scopeAuthorizer.Demand(SalesPermissions.OrderManage, body.LegalEntityId, cancellationToken);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        var quotationDate = Format.EnsureDate(body.QuotationDate, "quotationDate");
        var requestedDeliveryDate = Format.EnsureDate(body.RequestedDeliveryDate, "requestedDeliveryDate");
        var quotationId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var draft = await QuotationComposer.BuildAsync(
            tenantId,
            entity,
            body.CustomerId,
            quotationDate,
            requestedDeliveryDate,
            body.Lines,
            revisionId,
            session.UserId,
            partners,
            customerCreditSettings,
            items,
            priceResolver,
            uomConverter,
            scopeAuthorizer,
            configuration,
            cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var allocated = await numbering.Allocate(
            new DocumentNumberRequest("Sales", "quotation", body.LegalEntityId),
            cancellationToken);

        var quotation = new Quotation
        {
            Id = quotationId,
            TenantId = tenantId,
            CurrentRevisionId = revisionId,
            Version = 1,
            DocumentNumber = allocated.Value,
            LegalEntityId = body.LegalEntityId,
            CustomerId = body.CustomerId,
            Status = QuotationStatuses.Draft,
            QuotationDate = draft.QuotationDate,
            RequestedDeliveryDate = draft.RequestedDeliveryDate,
            ValidityEndDate = draft.ValidityEndDate,
            Currency = entity.BaseCurrency,
            TotalAmount = draft.TotalAmount,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var revision = new QuotationRevision
        {
            Id = revisionId,
            TenantId = tenantId,
            QuotationId = quotationId,
            RevisionNumber = 1,
            Version = 1,
            Status = QuotationStatuses.Draft,
            QuotationDate = draft.QuotationDate,
            RequestedDeliveryDate = draft.RequestedDeliveryDate,
            ValidityEndDate = draft.ValidityEndDate,
            Currency = entity.BaseCurrency,
            TotalAmount = draft.TotalAmount,
            CreatedBy = session.UserId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.Quotations.Add(quotation);
        database.QuotationRevisions.Add(revision);
        database.QuotationRevisionLines.AddRange(draft.Lines);

        var eventId = Guid.NewGuid();
        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "QuotationCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    quotationId,
                    revisionId,
                    revisionNumber = revision.RevisionNumber,
                    quotation.DocumentNumber,
                    quotation.LegalEntityId,
                    quotation.CustomerId,
                    quotation.QuotationDate,
                    quotation.ValidityEndDate,
                    quotation.Currency,
                    quotation.TotalAmount,
                    lines = draft.Lines.Select(x => new
                    {
                        x.ItemId,
                        x.Quantity,
                        x.Uom,
                        x.UnitPrice,
                        x.PriceSource,
                        x.PriceReferenceId,
                        x.PriceListCode,
                        x.PriceBreakMinimumQuantity,
                        x.DiscountPercent,
                        x.LineAmount,
                    }),
                },
                now,
                SalesRequestContext.CorrelationId(httpContextAccessor.HttpContext)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "Quotation",
                quotation.Id,
                quotation.LegalEntityId,
                null,
                new
                {
                    quotation.DocumentNumber,
                    quotation.CustomerId,
                    quotation.TotalAmount,
                    revisionId,
                    revisionNumber = revision.RevisionNumber,
                    lineCount = draft.Lines.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(quotation.Version);
        return Results.Created(
            $"/api/v1/quotations/{quotation.Id}",
            QuotationQueries.View(quotation, revision, draft.Lines));
    }
}
