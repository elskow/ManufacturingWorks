using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Accounting;

internal static class PaymentProviders
{
    internal const string Midtrans = "midtrans";
    internal const string Xendit = "xendit";
    internal const string Doku = "doku";
    internal const string Bca = "bca";
}

internal static class PaymentEnvironments
{
    internal const string Sandbox = "sandbox";
    internal const string Production = "production";

    internal static string Normalize(string? value)
    {
        var environment = (value ?? "").Trim().ToLowerInvariant();
        return environment is Sandbox or Production
            ? environment
            : throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
                "Payment provider environment must be sandbox or production.",
                "environment", "Supported: sandbox, production.");
    }
}

internal static class PaymentMethods
{
    internal const string Qris = "qris";
    internal const string VirtualAccount = "va";

    internal static string Normalize(string? value)
    {
        var method = (value ?? "").Trim().ToLowerInvariant();
        return method is Qris or VirtualAccount
            ? method
            : throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                "Payment method must be qris or va.",
                "method", "Supported: qris, va.");
    }

    internal static Rejection UnsupportedBankCode(string supported) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
            "The virtual account bank code is not supported by the provider adapter.",
            "bankCode", $"Supported: {supported}.");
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
    private readonly IDataProtector _protector = provider.CreateProtector("ManufacturingWorks.Accounting.PaymentProvider.v1");

    internal string Protect(string value) => _protector.Protect(value);

    internal string Unprotect(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw NotConfigured();
        }

        try
        {
            return _protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            throw NotConfigured();
        }
    }

    internal string? TryUnprotect(string? value)
    {
        try
        {
            return string.IsNullOrWhiteSpace(value) ? null : Unprotect(value);
        }
        catch (Rejection)
        {
            return null;
        }
    }

    private static Rejection NotConfigured() =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
            "The stored payment provider credential cannot be decrypted; configure the provider again.");
}

internal sealed record PaymentProviderCredentialField(
    string Key, string Label, string Description, bool Secret, bool Required, int MaxLength,
    bool AllowColon, bool Multiline = false);

internal sealed record PaymentProviderBank(string Code, string Label);

internal sealed record PaymentProviderMethod(string Code, string Label, IReadOnlyList<PaymentProviderBank> Banks);

internal sealed record PaymentProviderCallbackDescriptor(string Label, string Path, string Description);

internal static class PaymentProviderDefinition
{
    internal static PaymentProviderCredentialField Field(
        string key, string label, string description,
        bool secret, bool required, int maxLength, bool allowColon = false, bool multiline = false) =>
        new(key, label, description, secret, required, maxLength, allowColon, multiline);

    internal static PaymentProviderMethod Qris() => new(PaymentMethods.Qris, "QRIS", []);

    internal static PaymentProviderMethod VirtualAccount(params (string Code, string Label)[] banks) =>
        new(
            PaymentMethods.VirtualAccount, "Virtual account",
            banks.Select(bank => new PaymentProviderBank(bank.Code, bank.Label)).ToList());
}

internal sealed record PaymentProviderDescriptor(
    string Code, string Name, string Description, string CallbackPath,
    IReadOnlyList<PaymentProviderCredentialField> CredentialFields,
    IReadOnlyList<PaymentProviderMethod> Methods)
{
    internal IReadOnlyList<PaymentProviderCallbackDescriptor> Callbacks { get; init; } = [];

    internal IReadOnlyList<PaymentProviderCallbackDescriptor> CallbackList =>
        Callbacks.Count > 0
            ? Callbacks
            : [new("Callback URL", CallbackPath, "Register this URL in the provider dashboard for payment callbacks.")];

    internal PaymentProviderCredentialField? FindField(string key) =>
        CredentialFields.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));

    internal PaymentProviderMethod? FindMethod(string code) =>
        Methods.FirstOrDefault(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase));
}

internal sealed record PaymentChargeRequest(
    string Environment, string Reference, decimal Amount, string Currency,
    string InvoiceNumber, string Method, string? BankCode);

internal sealed record PaymentChargeResult(string ProviderReference, string RedirectUrl);

internal sealed record PaymentCallbackEvent(
    string Reference, decimal Amount, string? Currency, string? TransactionId,
    string? Status, DateTimeOffset? PaidAt, string? FailureReason);

internal sealed record PaymentCallbackVerification(
    JsonElement Body, byte[] RawBody, IReadOnlyDictionary<string, string> Headers,
    string RequestPath, string CallbackSecret);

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

internal sealed class PaymentProviderRegistry(IEnumerable<IPaymentProviderAdapter> adapters)
{
    private readonly IReadOnlyDictionary<string, IPaymentProviderAdapter> _adapters =
        adapters.ToDictionary(x => x.Descriptor.Code, StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<IPaymentProviderAdapter> All =>
        _adapters.Values.OrderBy(x => x.Descriptor.Name, StringComparer.Ordinal).ToList();

    internal IPaymentProviderAdapter Require(string? provider)
    {
        var code = (provider ?? "").Trim().ToLowerInvariant();
        return code.Length > 0 && _adapters.TryGetValue(code, out var adapter)
            ? adapter
            : throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNSUPPORTED,
                "The payment provider is not supported.",
                "provider", $"Supported: {string.Join(", ", _adapters.Keys.Order(StringComparer.Ordinal))}.");
    }

    internal IPaymentProviderAdapter? Find(string? provider) =>
        _adapters.TryGetValue((provider ?? "").Trim(), out var adapter) ? adapter : null;
}

internal static class PaymentProviderCredentials
{
    internal static IReadOnlyDictionary<string, string> Read(
        IPaymentProviderAdapter adapter,
        PaymentSecretProtector protector,
        PaymentProviderSetting setting) =>
        adapter.ReadCredentials(protector.Unprotect(setting.CredentialsProtected));

    internal static IReadOnlyDictionary<string, string>? TryRead(
        IPaymentProviderAdapter adapter,
        PaymentSecretProtector protector,
        PaymentProviderSetting setting)
    {
        try
        {
            return Read(adapter, protector, setting);
        }
        catch (Rejection)
        {
            return null;
        }
    }

    internal static Rejection InvalidSetting(string fieldName, string message) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_SETTING_INVALID,
            "The payment provider credential is not valid.",
            $"credentials.{fieldName}", message);

    internal static string Protect(
        PaymentSecretProtector protector,
        IReadOnlyDictionary<string, string> credentials) =>
        protector.Protect(JsonSerializer.Serialize(credentials
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)));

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
                    parsed[property.Name] = property.Value.ValueKind == JsonValueKind.String
                        ? property.Value.GetString() ?? ""
                        : throw Incomplete(provider);
                }

                return parsed.Count > 0 ? parsed : throw Incomplete(provider);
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
            return new Dictionary<string, string>(StringComparer.Ordinal) { ["serverKey"] = decrypted };
        }

        throw Incomplete(provider);
    }

    internal static string Require(
        IReadOnlyDictionary<string, string> credentials,
        string provider,
        string key) =>
        credentials.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                "The stored payment provider credential is incomplete; configure the provider again.",
                key, "Missing.");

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
            fieldName, message);

    private static Rejection Incomplete(string provider) =>
        new(
            RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
            "The stored payment provider credential cannot be read; configure the provider again.",
            "provider", provider);
}

internal sealed record ConfiguredPaymentProvider(
    PaymentProviderSetting Setting, IPaymentProviderAdapter Adapter,
    IReadOnlyDictionary<string, string> Credentials, string CallbackSecret);

internal static class PaymentIntegrationStore
{
    internal static string InstructionEnvironment(IHostEnvironment hostEnvironment) =>
        hostEnvironment.IsProduction() ? PaymentEnvironments.Production : PaymentEnvironments.Sandbox;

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
                x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId
                    && x.Provider == adapter.Descriptor.Code && x.Environment == environment && x.IsActive,
                cancellationToken);

        if (setting is null)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_NOT_CONFIGURED,
                $"No active {adapter.Descriptor.Name} payment provider credential is configured for the {environment} environment.",
                new Dictionary<string, string> { ["provider"] = adapter.Descriptor.Code, ["environment"] = environment });
        }

        var credentials = PaymentProviderCredentials.Read(adapter, protector, setting);
        var callbackSecret = adapter.CallbackSecret(credentials);
        return new ConfiguredPaymentProvider(setting, adapter, credentials, callbackSecret);
    }
}

internal static class PaymentJson
{
    internal static HttpRequestMessage PostJsonRequest(string url, HttpContent content, string? basicKey = null)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, url);

        if (basicKey is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{basicKey}:")));
        }

        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Content = content;
        return message;
    }

    internal static async Task<T> SendJsonAsync<T>(
        HttpClient http,
        HttpRequestMessage message,
        string provider,
        Func<JsonElement, T> read,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.SendAsync(message, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw ProviderUnavailable(provider);
            }

            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(cancellationToken));
            return read(document.RootElement);
        }
        catch (Exception exception) when ((exception is HttpRequestException or JsonException)
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw ProviderUnavailable(provider);
        }
    }

    internal static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    internal static JsonDocument ParseCallbackBody(byte[] rawBody)
    {
        try
        {
            return JsonDocument.Parse(rawBody);
        }
        catch (JsonException)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_PAYMENT_CALLBACK_INVALID, "The payment notification body is not valid JSON.", "body", "Invalid.");
        }
    }

    internal static void RequireObject(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw CallbackInvalid("A payment notification JSON object is required.", "body");
        }
    }

    internal static string RequireReference(string? value, string provider, bool rejectControlCharacters = false) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 256
        && (!rejectControlCharacters || !value.Any(char.IsControl))
            ? value
            : throw ProviderUnavailable(provider);

    internal static string RequireRedirectUrl(string? value, IReadOnlyList<string> allowedHosts, string provider) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 2048
        && Uri.TryCreate(value, UriKind.Absolute, out var redirect)
        && redirect.Scheme == Uri.UriSchemeHttps
        && allowedHosts.Contains(redirect.Host, StringComparer.OrdinalIgnoreCase)
            ? value
            : throw ProviderUnavailable(provider);

    internal static string? Header(IReadOnlyDictionary<string, string> headers, string name) =>
        headers.TryGetValue(name, out var value) ? value : null;

    internal static string RequestPath(HttpRequest request) =>
        (request.PathBase.Value ?? "") + (request.Path.Value ?? "/");

    internal static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;

    internal static string RequiredString(JsonElement body, string name, int maxLength)
    {
        var value = OptionalString(body, name);
        return !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength
            ? value
            : throw CallbackInvalid($"{name} is required and must be at most {maxLength} characters.", name);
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
            _ => ""
        };
        return value.Length > 0 && value.Length <= maxLength
            ? value
            : throw CallbackInvalid($"{name} is invalid.", name);
    }

    internal static decimal RequiredAmount(JsonElement body, string name) =>
        ParseAmount(RequiredScalar(body, name, 64), name);

    internal static decimal ParseAmount(string raw, string name) =>
        decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : throw CallbackInvalid($"{name} is not a decimal amount.", name);

    internal static string? OptionalString(JsonElement body, string name) =>
        body.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()?.Trim()
            : null;

    internal static JsonElement RequiredObject(JsonElement body, string name) =>
        body.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Object
            ? element
            : throw CallbackInvalid($"{name} must be an object.", name);

    internal static DateTimeOffset? ParseDate(string? raw) =>
        !string.IsNullOrWhiteSpace(raw)
        && DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;

    internal static Rejection CallbackInvalid(string message, string field) =>
        new(RejectionCodes.ACCOUNTING_PAYMENT_CALLBACK_INVALID, message, field, "Invalid.");

    internal static Rejection ProviderUnavailable(string provider) =>
        new(RejectionCodes.ACCOUNTING_PAYMENT_PROVIDER_UNAVAILABLE,
            "The payment provider did not return a usable payment instruction.", "provider", provider);

    internal static bool FixedTimeEquals(string expected, string actual) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(actual)));
}
