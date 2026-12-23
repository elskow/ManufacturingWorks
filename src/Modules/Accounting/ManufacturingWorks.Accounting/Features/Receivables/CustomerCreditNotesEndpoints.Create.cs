using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerCreditNotesEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IBusinessPartnerDirectory partners,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CustomerCreditNoteCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var requestFingerprint = Subledger.RequestFingerprint(body);

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerCreditNoteCreate,
            requestFingerprint,
            cancellationToken);

        var replayed = await ReplayAsync(database, tenantId, idempotent, body, cancellationToken);

        if (replayed is not null)
        {
            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);
            return replayed;
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);

        var outcome = await CustomerCreditNoteWriter.CreateAsync(
            database,
            legalEntities,
            fxRates,
            partners,
            numbering,
            auditTrail,
            tenantId,
            session.UserId,
            httpContext.TraceIdentifier,
            DateTimeOffset.UtcNow,
            new CustomerCreditNoteCommand(
                body.LegalEntityId,
                body.CustomerId,
                body.CorrectsInvoiceId,
                body.CreditDate,
                body.Currency,
                body.Reason,
                body.Lines,
                idempotencyKey,
                requestFingerprint),
            cancellationToken);

        httpContext.SetVersionHeader(outcome.CreditNote.Version);
        return Results.Created(
            $"/api/v1/customer-credit-notes/{outcome.CreditNote.Id}",
            View(outcome.CreditNote, outcome.Lines));
    }
}
