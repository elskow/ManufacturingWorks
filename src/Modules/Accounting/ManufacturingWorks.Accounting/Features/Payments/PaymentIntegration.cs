using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Accounting;

internal static class PaymentProviders
{
    internal const string Midtrans = "midtrans";
    internal const string Xendit = "xendit";
    internal const string Doku = "doku";
    internal const string Bca = "bca";

    internal static string Normalize(string? value)
    {
        var provider = (value ?? "").Trim().ToLowerInvariant();

        if (provider is not (Midtrans or Xendit or Doku or Bca))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNSUPPORTED,
                "The payment provider is not supported.",
                new Dictionary<string, string> { ["provider"] = "Supported: midtrans, xendit, doku, bca." });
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
        if (string.IsNullOrWhiteSpace(value))
        {
            throw NotConfigured();
        }

        try
        {
            return protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            throw NotConfigured();
        }
    }

    private static Rejection NotConfigured() =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
            "The stored payment provider credential cannot be decrypted; configure the provider again.");
}

internal sealed record PaymentProviderCredentialField(
    string Key,
    string Label,
    string Description,
    bool Secret,
    bool Required,
    int MaxLength,
    bool AllowColon,
    bool Multiline = false);

internal sealed record PaymentProviderBank(string Code, string Label);

internal sealed record PaymentProviderMethod(
    string Code,
    string Label,
    IReadOnlyList<PaymentProviderBank> Banks);

internal sealed record PaymentProviderCallbackDescriptor(
    string Label,
    string Path,
    string Description);

internal sealed record PaymentProviderDescriptor(
    string Code,
    string Name,
    string Description,
    string CallbackPath,
    IReadOnlyList<PaymentProviderCredentialField> CredentialFields,
    IReadOnlyList<PaymentProviderMethod> Methods)
{
    internal IReadOnlyList<PaymentProviderCallbackDescriptor> Callbacks { get; init; } = [];

    internal IReadOnlyList<PaymentProviderCallbackDescriptor> CallbackList =>
        Callbacks.Count > 0
            ? Callbacks
            :
            [
                new(
                    "Callback URL",
                    CallbackPath,
                    "Register this URL in the provider dashboard for payment callbacks."),
            ];

    internal PaymentProviderCredentialField? FindField(string key) =>
        CredentialFields.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));

    internal PaymentProviderMethod? FindMethod(string code) =>
        Methods.FirstOrDefault(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase));
}

internal sealed record PaymentChargeRequest(
    string Environment,
    string Reference,
    decimal Amount,
    string Currency,
    string InvoiceNumber,
    string Method,
    string? BankCode);

internal sealed record PaymentChargeResult(string ProviderReference, string RedirectUrl);

internal sealed record PaymentCallbackEvent(
    string Reference,
    decimal Amount,
    string? Currency,
    string? TransactionId,
    string? Status,
    DateTimeOffset? PaidAt,
    string? FailureReason);

internal sealed record PaymentCallbackVerification(
    JsonElement Body,
    byte[] RawBody,
    IReadOnlyDictionary<string, string> Headers,
    string RequestPath,
    string CallbackSecret);

internal sealed record PaymentProviderPublicIdentity(string Identifier, string Account);

internal interface IPaymentProviderPublicIdentity
{
    PaymentProviderPublicIdentity PublicIdentity(IReadOnlyDictionary<string, string> credentials);
}

internal interface IPaymentProviderCredentialValidator
{
    void ValidateCredentials(IReadOnlyDictionary<string, string> credentials);
}

internal interface IPaymentProviderAdapter
{
    PaymentProviderDescriptor Descriptor { get; }

    IReadOnlyDictionary<string, string> ReadCredentials(string decrypted);

    string CallbackSecret(IReadOnlyDictionary<string, string> credentials);

    Task<PaymentChargeResult> CreateChargeAsync(
        PaymentChargeRequest request,
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken);

    PaymentCallbackEvent ParseCallback(JsonElement body);

    bool VerifyCallback(PaymentCallbackVerification verification);
}

internal sealed class PaymentProviderRegistry
{
    private readonly IReadOnlyDictionary<string, IPaymentProviderAdapter> adapters;

    internal PaymentProviderRegistry(IEnumerable<IPaymentProviderAdapter> adapters)
    {
        this.adapters = adapters.ToDictionary(x => x.Descriptor.Code, StringComparer.OrdinalIgnoreCase);
    }

    internal IReadOnlyList<IPaymentProviderAdapter> All =>
        adapters.Values.OrderBy(x => x.Descriptor.Name, StringComparer.Ordinal).ToList();

    internal IPaymentProviderAdapter Require(string? provider)
    {
        var code = (provider ?? "").Trim().ToLowerInvariant();

        if (code.Length == 0 || !adapters.TryGetValue(code, out var adapter))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNSUPPORTED,
                "The payment provider is not supported.",
                new Dictionary<string, string>
                {
                    ["provider"] = $"Supported: {string.Join(", ", adapters.Keys.Order(StringComparer.Ordinal))}.",
                });
        }

        return adapter;
    }

    internal IPaymentProviderAdapter? Find(string? provider)
    {
        var code = (provider ?? "").Trim();
        return adapters.TryGetValue(code, out var adapter) ? adapter : null;
    }
}

internal static class PaymentProviderCredentials
{
    internal static IReadOnlyDictionary<string, string> Read(
        IPaymentProviderAdapter adapter,
        PaymentSecretProtector protector,
        PaymentProviderSetting setting)
    {
        var decrypted = protector.Unprotect(setting.CredentialsProtected);
        return adapter.ReadCredentials(decrypted);
    }

    internal static Rejection InvalidSetting(string fieldName, string message) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
            "The payment provider credential is not valid.",
            new Dictionary<string, string> { [$"credentials.{fieldName}"] = message });

    internal static string Protect(
        PaymentSecretProtector protector,
        IReadOnlyDictionary<string, string> credentials)
    {
        var ordered = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var pair in credentials)
        {
            ordered[pair.Key] = pair.Value;
        }

        return protector.Protect(JsonSerializer.Serialize(ordered));
    }

    internal static Dictionary<string, string> ParseStored(string provider, string decrypted)
    {
        if (string.IsNullOrWhiteSpace(decrypted))
        {
            throw Incomplete(provider);
        }

        try
        {
            using var document = JsonDocument.Parse(decrypted);

            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var parsed = new Dictionary<string, string>(StringComparer.Ordinal);

                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        throw Incomplete(provider);
                    }

                    parsed[property.Name] = property.Value.GetString() ?? "";
                }

                if (parsed.Count == 0)
                {
                    throw Incomplete(provider);
                }

                return parsed;
            }
        }
        catch (JsonException)
        {
        }

        if (provider == PaymentProviders.Midtrans
            && decrypted.Length is > 0 and <= 256
            && decrypted.All(ch => !char.IsControl(ch))
            && !decrypted.Contains(':'))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["serverKey"] = decrypted,
            };
        }

        throw Incomplete(provider);
    }

    internal static string Require(
        IReadOnlyDictionary<string, string> credentials,
        string provider,
        string key)
    {
        if (!credentials.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                "The stored payment provider credential is incomplete; configure the provider again.",
                new Dictionary<string, string> { [key] = "Missing." });
        }

        return value;
    }

    internal static string ValidateField(PaymentProviderCredentialField field, string? raw)
    {
        var value = (raw ?? "").Trim();
        var fieldName = $"credentials.{field.Key}";

        if (value.Length == 0)
        {
            throw FieldInvalid(fieldName, field, $"{field.Label} is required.");
        }

        if (value.Length > field.MaxLength)
        {
            throw FieldInvalid(fieldName, field, $"{field.Label} must be at most {field.MaxLength} characters.");
        }

        if (value.Any(ch => char.IsControl(ch) && (!field.Multiline || ch is not ('\r' or '\n'))))
        {
            throw FieldInvalid(fieldName, field, $"{field.Label} contains invalid characters.");
        }

        if (!field.AllowColon && value.Contains(':'))
        {
            throw FieldInvalid(fieldName, field, $"{field.Label} must not contain a colon.");
        }

        return value;
    }

    private static Rejection FieldInvalid(string fieldName, PaymentProviderCredentialField field, string message) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
            $"{field.Label} is not valid.",
            new Dictionary<string, string> { [fieldName] = message });

    private static Rejection Incomplete(string provider) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
            "The stored payment provider credential cannot be read; configure the provider again.",
            new Dictionary<string, string> { ["provider"] = provider });
}

internal sealed record ConfiguredPaymentProvider(
    PaymentProviderSetting Setting,
    IPaymentProviderAdapter Adapter,
    IReadOnlyDictionary<string, string> Credentials,
    string CallbackSecret);

internal static class PaymentIntegrationStore
{
    internal static string InstructionEnvironment(IHostEnvironment hostEnvironment) =>
        hostEnvironment.IsProduction()
            ? PaymentEnvironments.Production
            : PaymentEnvironments.Sandbox;

    internal static async Task<ConfiguredPaymentProvider> RequireActiveAsync(
        AccountingDbContext database,
        PaymentProviderRegistry registry,
        PaymentSecretProtector protector,
        IHostEnvironment hostEnvironment,
        Guid tenantId,
        Guid legalEntityId,
        string provider,
        CancellationToken cancellationToken)
    {
        var adapter = registry.Require(provider);
        var environment = InstructionEnvironment(hostEnvironment);
        var setting = await database.PaymentProviderSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Provider == adapter.Descriptor.Code
                    && x.Environment == environment
                    && x.IsActive,
                cancellationToken);

        if (setting is null)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                $"No active {adapter.Descriptor.Name} payment provider credential is configured for the {environment} environment.",
                new Dictionary<string, string>
                {
                    ["provider"] = adapter.Descriptor.Code,
                    ["environment"] = environment,
                });
        }

        var credentials = PaymentProviderCredentials.Read(adapter, protector, setting);
        var callbackSecret = adapter.CallbackSecret(credentials);
        return new ConfiguredPaymentProvider(setting, adapter, credentials, callbackSecret);
    }
}

internal static class PaymentJson
{
    internal static string RequiredString(JsonElement body, string name, int maxLength)
    {
        var value = OptionalString(body, name);

        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
        {
            throw CallbackInvalid($"{name} is required and must be at most {maxLength} characters.", name);
        }

        return value;
    }

    internal static string RequiredScalar(JsonElement body, string name, int maxLength)
    {
        if (!body.TryGetProperty(name, out var element))
        {
            throw CallbackInvalid($"{name} is required.", name);
        }

        var value = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? "",
            JsonValueKind.Number => element.GetRawText(),
            _ => "",
        };

        if (value.Length == 0 || value.Length > maxLength)
        {
            throw CallbackInvalid($"{name} is invalid.", name);
        }

        return value;
    }

    internal static decimal RequiredAmount(JsonElement body, string name)
    {
        var raw = RequiredScalar(body, name, 64);

        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw CallbackInvalid($"{name} is not a decimal amount.", name);
        }

        return amount;
    }

    internal static string? OptionalString(JsonElement body, string name) =>
        body.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()?.Trim()
            : null;

    internal static JsonElement RequiredObject(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Object)
        {
            throw CallbackInvalid($"{name} must be an object.", name);
        }

        return element;
    }

    internal static DateTimeOffset? ParseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    internal static Rejection CallbackInvalid(string message, string field) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_CALLBACK_INVALID,
            message,
            new Dictionary<string, string> { [field] = "Invalid." });

    internal static Rejection ProviderUnavailable(string provider) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNAVAILABLE,
            "The payment provider did not return a usable payment instruction.",
            new Dictionary<string, string> { ["provider"] = provider });

    internal static bool FixedTimeEquals(string expected, string actual)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(actual));
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }
}
