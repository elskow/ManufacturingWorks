using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class PaymentProviders
{
    internal const string Midtrans = "midtrans";

    internal static string Normalize(string? value)
    {
        var provider = (value ?? "").Trim().ToLowerInvariant();

        if (provider is not PaymentProviders.Midtrans)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNSUPPORTED,
                "Only the midtrans payment provider is supported.",
                new Dictionary<string, string> { ["provider"] = "Supported: midtrans." });
        }

        return provider;
    }
}

internal static class PaymentEnvironments
{
    internal const string Sandbox = "sandbox";
    internal const string Production = "production";

    internal static string Normalize(string? value)
    {
        var environment = (value ?? "").Trim().ToLowerInvariant();

        if (environment is not (Sandbox or Production))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                "Payment provider environment must be sandbox or production.",
                new Dictionary<string, string> { ["environment"] = "Supported: sandbox, production." });
        }

        return environment;
    }
}

internal static class PaymentMethods
{
    internal const string Qris = "qris";
    internal const string VirtualAccount = "va";

    internal static string Normalize(string? value)
    {
        var method = (value ?? "").Trim().ToLowerInvariant();

        if (method is not (Qris or VirtualAccount))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                "Payment method must be qris or va.",
                new Dictionary<string, string> { ["method"] = "Supported: qris, va." });
        }

        return method;
    }
}

internal static class PaymentInstructionStatuses
{
    internal const string Pending = "pending";
    internal const string Paid = "paid";
    internal const string Expired = "expired";
    internal const string Failed = "failed";
    internal const string Cancelled = "cancelled";
}

internal sealed class PaymentSecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("ManufacturingWorks.Accounting.PaymentProvider.v1");

    internal string Protect(string value) => protector.Protect(value);

    internal string Unprotect(string value)
    {
        try
        {
            return protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                "The stored payment provider credential cannot be decrypted; configure the provider again.");
        }
    }
}

internal sealed record MidtransChargeResult(string Token, string RedirectUrl);

internal sealed class MidtransSnapClient(HttpClient http)
{
    internal async Task<MidtransChargeResult> CreateSnapAsync(
        string environment,
        string serverKey,
        string reference,
        decimal amount,
        string invoiceNumber,
        string method,
        string? bankCode,
        CancellationToken cancellationToken)
    {
        var endpoint = environment == PaymentEnvironments.Production
            ? "https://app.midtrans.com/snap/v1/transactions"
            : "https://app.sandbox.midtrans.com/snap/v1/transactions";
        var wholeAmount = decimal.Truncate(amount);
        var name = $"Invoice {invoiceNumber}".Trim();
        var itemName = name.Length > 50 ? name[..50] : name;
        var enabled = EnabledPayments(method, bankCode);

        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
        message.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{serverKey}:")));
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Content = JsonContent.Create(new
        {
            transaction_details = new
            {
                order_id = reference,
                gross_amount = wholeAmount,
            },
            item_details = new[]
            {
                new
                {
                    id = invoiceNumber,
                    price = wholeAmount,
                    quantity = 1,
                    name = itemName,
                },
            },
            enabled_payments = enabled,
        });

        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(message, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw ProviderUnavailable();
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw ProviderUnavailable();
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw ProviderUnavailable();
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                var token = root.TryGetProperty("token", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.String
                    ? tokenElement.GetString()?.Trim()
                    : null;
                var redirectUrl = root.TryGetProperty("redirect_url", out var redirectElement) && redirectElement.ValueKind == JsonValueKind.String
                    ? redirectElement.GetString()?.Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(token)
                    || token.Length > 256
                    || string.IsNullOrWhiteSpace(redirectUrl)
                    || redirectUrl.Length > 2048
                    || !Uri.TryCreate(redirectUrl, UriKind.Absolute, out var redirect)
                    || redirect.Scheme != Uri.UriSchemeHttps
                    || !string.Equals(redirect.Host, ExpectedHost(environment), StringComparison.OrdinalIgnoreCase))
                {
                    throw ProviderUnavailable();
                }

                return new MidtransChargeResult(token, redirectUrl);
            }
            catch (JsonException)
            {
                throw ProviderUnavailable();
            }
        }
    }

    private static IReadOnlyList<string> EnabledPayments(string method, string? bankCode)
    {
        if (method == PaymentMethods.Qris)
        {
            return ["other_qris"];
        }

        var paymentType = (bankCode ?? "").Trim().ToLowerInvariant() switch
        {
            "bca" => "bca_va",
            "bni" => "bni_va",
            "bri" => "bri_va",
            "permata" => "permata_va",
            "cimb" => "cimb_va",
            "danamon" => "danamon_va",
            "bsi" => "bsi_va",
            "mandiri" => "echannel",
            "seabank" => "seabank_va",
            "saqu" => "saqu_va",
            _ => throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                "The virtual account bank code is not supported by the provider adapter.",
                new Dictionary<string, string>
                {
                    ["bankCode"] = "Supported: bca, bni, bri, permata, cimb, danamon, bsi, mandiri, seabank, saqu.",
                }),
        };

        return [paymentType];
    }

    private static string ExpectedHost(string environment) =>
        environment == PaymentEnvironments.Production ? "app.midtrans.com" : "app.sandbox.midtrans.com";

    private static Rejection ProviderUnavailable() =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNAVAILABLE,
            "The payment provider did not return a usable payment instruction.",
            new Dictionary<string, string> { ["provider"] = "Unavailable." });
}

internal static class PaymentIntegrationStore
{
    internal static async Task<(PaymentProviderSetting Setting, string ServerKey)> RequireActiveAsync(
        AccountingDbContext database,
        PaymentSecretProtector protector,
        Guid tenantId,
        Guid legalEntityId,
        string provider,
        CancellationToken cancellationToken)
    {
        var setting = await database.PaymentProviderSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Provider == provider
                    && x.IsActive,
                cancellationToken);

        if (setting is null)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                "No active payment provider credential is configured for this legal entity.",
                new Dictionary<string, string> { ["provider"] = provider });
        }

        return (setting, protector.Unprotect(setting.ServerKeyProtected));
    }

    internal static string RequiredServerKey(string? raw, bool required)
    {
        var value = (raw ?? "").Trim();

        if (value.Length == 0)
        {
            if (required)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                    "A payment provider server key is required.",
                    new Dictionary<string, string> { ["serverKey"] = "Required." });
            }

            return "";
        }

        if (value.Length > 256 || value.Any(char.IsControl) || value.Contains(':'))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                "The payment provider server key is not valid.",
                new Dictionary<string, string> { ["serverKey"] = "1-256 printable characters without a colon." });
        }

        return value;
    }
}
