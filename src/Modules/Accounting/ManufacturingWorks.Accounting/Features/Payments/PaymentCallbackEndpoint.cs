using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Accounting;

internal sealed record PaymentCallbackAckView(string Status, Guid? PaymentInstructionId, Guid? CustomerReceiptId);

internal static class PaymentCallbackEndpoint
{
    internal static async Task<IResult> Notification(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var rawBody = await ReadCallbackBodyAsync(httpContext.Request, cancellationToken);
        using var document = ParseCallbackBody(rawBody);
        var body = document.RootElement;
        var routeProvider = httpContext.Request.RouteValues["provider"]?.ToString() ?? PaymentProviders.Midtrans;
        var adapter = registry.Require(routeProvider);
        var providerCode = adapter.Descriptor.Code;
        var callback = adapter.ParseCallback(body);
        var intent = await database.PaymentInstructions
            .FirstOrDefaultAsync(x => x.Reference == callback.Reference, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_INSTRUCTION_NOT_FOUND,
                "No payment instruction matches the payment notification.");

        if (!string.Equals(intent.Provider, providerCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_INSTRUCTION_NOT_FOUND,
                "No payment instruction matches the payment notification.");
        }

        if (hostEnvironment.IsProduction() && intent.Environment != PaymentEnvironments.Production)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_ENVIRONMENT_UNSUPPORTED,
                "Sandbox payment callbacks are disabled in production.",
                new Dictionary<string, string> { ["environment"] = intent.Environment });
        }

        var setting = await database.PaymentProviderSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == intent.TenantId
                    && x.LegalEntityId == intent.LegalEntityId
                    && x.Provider == providerCode
                    && x.Environment == intent.Environment,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                "The payment provider credential is not configured for this payment instruction.");

        var verificationSecrets = new List<string>();
        Rejection? credentialFailure = null;

        if (!string.IsNullOrWhiteSpace(intent.CallbackSecretProtected))
        {
            try
            {
                verificationSecrets.Add(protector.Unprotect(intent.CallbackSecretProtected));
            }
            catch (Rejection exception)
            {
                credentialFailure = exception;
            }
        }

        try
        {
            var currentCredentials = PaymentProviderCredentials.Read(adapter, protector, setting);
            var currentSecret = adapter.CallbackSecret(currentCredentials);

            if (!verificationSecrets.Contains(currentSecret, StringComparer.Ordinal))
            {
                verificationSecrets.Add(currentSecret);
            }
        }
        catch (Rejection exception)
        {
            credentialFailure ??= exception;
        }

        if (verificationSecrets.Count == 0)
        {
            throw credentialFailure ?? new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                "The payment provider credential is not configured for this payment instruction.");
        }

        var headers = httpContext.Request.Headers.ToDictionary(
            header => header.Key,
            header => header.Value.ToString(),
            StringComparer.OrdinalIgnoreCase);
        var requestPath = (httpContext.Request.PathBase.Value ?? "") + (httpContext.Request.Path.Value ?? "/");

        if (!verificationSecrets.Any(secret => adapter.VerifyCallback(
                new PaymentCallbackVerification(body, rawBody, headers, requestPath, secret))))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_SIGNATURE_INVALID,
                "The payment notification signature or callback token is invalid.");
        }

        if (Amounts.RoundMoney(callback.Amount) != Amounts.RoundMoney(intent.Amount))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_AMOUNT_MISMATCH,
                "The payment notification amount does not match the payment instruction.",
                new Dictionary<string, string>
                {
                    ["amount"] = callback.Amount.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["expected"] = intent.Amount.ToString("0.0000", CultureInfo.InvariantCulture),
                });
        }

        if (!string.IsNullOrWhiteSpace(callback.Currency)
            && !string.Equals(callback.Currency, intent.Currency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_AMOUNT_MISMATCH,
                "The payment notification currency does not match the payment instruction.",
                new Dictionary<string, string>
                {
                    ["currency"] = callback.Currency,
                    ["expected"] = intent.Currency,
                });
        }

        var acknowledgement = await PaymentSettlement.ApplyAsync(
            database,
            scopeAuthorizer,
            legalEntities,
            partners,
            fxRates,
            numbering,
            auditTrail,
            httpContextAccessor,
            httpContext,
            intent,
            callback,
            providerCode,
            cancellationToken);
        return Results.Ok(acknowledgement);
    }

    private static async Task<byte[]> ReadCallbackBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private static JsonDocument ParseCallbackBody(byte[] rawBody)
    {
        try
        {
            return JsonDocument.Parse(rawBody);
        }
        catch (JsonException)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_CALLBACK_INVALID,
                "The payment notification body is not valid JSON.",
                new Dictionary<string, string> { ["body"] = "Invalid." });
        }
    }
}
