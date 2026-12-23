using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record PayNowInstructionView(
    string Schema,
    string Boundary,
    string InvoiceNumber,
    string PayeeName,
    string PayeeUen,
    string Currency,
    decimal Amount,
    string BillReference,
    string TransferType,
    DateTimeOffset GeneratedAt);

internal static class SingaporePaymentAdapters
{
    internal const string PayNowSchema = "manufacturingworks.paynow.v1";
    internal const string PayNowBoundary = "payment instruction only; present this reference through your PayNow acquirer or bank; no automatic collection";
    internal const string EntityRequired = "ACCOUNTING_PAYNOW_ENTITY_REQUIRED";
    internal const string UenRequired = "ACCOUNTING_PAYNOW_UEN_REQUIRED";
    internal const string CurrencyUnsupported = "ACCOUNTING_PAYNOW_CURRENCY_UNSUPPORTED";
    internal const string InvoiceNotPayable = "ACCOUNTING_PAYNOW_INVOICE_NOT_PAYABLE";

    internal static async Task<IResult> PayNow(
        Guid customerInvoiceId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var invoice = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == customerInvoiceId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, invoice.LegalEntityId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, invoice.LegalEntityId, cancellationToken);

        if (!string.Equals(entity.CountryCode, "SG", StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                EntityRequired,
                "PayNow instructions are available only for Singapore legal entities.",
                new Dictionary<string, string> { ["legalEntityId"] = invoice.LegalEntityId.ToString() });
        }

        var uen = entity.TaxRegistrationNumber?.Trim();

        if (string.IsNullOrWhiteSpace(uen))
        {
            throw new Rejection(
                UenRequired,
                "The Singapore legal entity has no UEN registered.",
                new Dictionary<string, string> { ["legalEntityId"] = invoice.LegalEntityId.ToString() });
        }

        if (!string.Equals(invoice.Currency, "SGD", StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                CurrencyUnsupported,
                "PayNow instructions support SGD invoices only.",
                new Dictionary<string, string> { ["currency"] = "SGD required." });
        }

        if (invoice.Status is not (SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid)
            || invoice.OpenAmount <= 0m)
        {
            throw new Rejection(
                InvoiceNotPayable,
                "Only a posted or partially paid invoice with an open balance can produce a PayNow instruction.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        var amount = Amounts.RoundMoney(invoice.OpenAmount);

        return Results.Ok(new PayNowInstructionView(
            PayNowSchema,
            PayNowBoundary,
            invoice.Number,
            entity.LegalEntityName ?? "",
            uen,
            "SGD",
            amount,
            invoice.Number,
            "paynow",
            DateTimeOffset.UtcNow));
    }
}
