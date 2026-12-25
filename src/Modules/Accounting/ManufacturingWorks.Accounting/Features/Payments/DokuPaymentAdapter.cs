using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ManufacturingWorks.Accounting;

internal sealed class DokuPaymentAdapter(DokuCheckoutClient client) : IPaymentProviderAdapter
{
    private static readonly PaymentProviderDescriptor ProviderDescriptor = new(
        PaymentProviders.Doku,
        "DOKU",
        "DOKU Checkout hosted payment page for QRIS and virtual accounts.",
        "/api/v1/integration/payments/doku/notification",
        [
            PaymentProviderDefinition.Field(
                "clientId", "Client ID",
                "DOKU Back Office Client ID used in request headers and callback verification.",
                false, true, 128),
            PaymentProviderDefinition.Field(
                "secretKey", "Secret key",
                "DOKU Back Office secret key used for HMAC-SHA256 request signatures and callback verification.",
                true, true, 256, allowColon: true)
        ],
        [
            PaymentProviderDefinition.Qris(),
            PaymentProviderDefinition.VirtualAccount(
                ("bca", "BCA"), ("bni", "BNI"), ("bri", "BRI"), ("bsi", "BSI"), ("cimb", "CIMB"),
                ("danamon", "Danamon"), ("mandiri", "Mandiri"), ("permata", "Permata"), ("btn", "BTN"),
                ("bnc", "BNC"), ("bss", "BSS"), ("bjb", "BJB"), ("sinarmas", "Sinarmas"), ("doku", "DOKU"))
        ]);

    public PaymentProviderDescriptor Descriptor => ProviderDescriptor;

    public IReadOnlyDictionary<string, string> ReadCredentials(string decrypted) =>
        PaymentProviderCredentials.ParseStored(PaymentProviders.Doku, decrypted);

    public string CallbackSecret(IReadOnlyDictionary<string, string> credentials)
    {
        var clientId = PaymentProviderCredentials.Require(credentials, PaymentProviders.Doku, "clientId");
        var secretKey = PaymentProviderCredentials.Require(credentials, PaymentProviders.Doku, "secretKey");
        return $"{clientId}\n{secretKey}";
    }

    public Task<PaymentChargeResult> CreateChargeAsync(
        PaymentChargeRequest request,
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken) =>
        client.CreateCheckoutAsync(
            request,
            PaymentProviderCredentials.Require(credentials, PaymentProviders.Doku, "clientId"),
            PaymentProviderCredentials.Require(credentials, PaymentProviders.Doku, "secretKey"),
            cancellationToken);

    public PaymentCallbackEvent ParseCallback(JsonElement body)
    {
        PaymentJson.RequireObject(body);
        var order = PaymentJson.RequiredObject(body, "order");
        var transaction = PaymentJson.RequiredObject(body, "transaction");
        var reference = PaymentJson.RequiredString(order, "invoice_number", 64);
        var amount = PaymentJson.RequiredAmount(order, "amount");
        var status = PaymentJson.RequiredString(transaction, "status", 32).ToUpperInvariant();

        return status == "SUCCESS"
            ? new PaymentCallbackEvent(
                reference,
                amount,
                null,
                PaymentJson.Truncate(PaymentJson.OptionalString(transaction, "original_request_id"), 128),
                PaymentInstructionStatuses.Paid,
                PaymentJson.ParseDate(PaymentJson.OptionalString(transaction, "date")),
                null)
            : new PaymentCallbackEvent(reference, amount, null, null, null, null, null);
    }

    public bool VerifyCallback(PaymentCallbackVerification verification)
    {
        var clientId = PaymentJson.Header(verification.Headers, "Client-Id");
        var requestId = PaymentJson.Header(verification.Headers, "Request-Id");
        var timestamp = PaymentJson.Header(verification.Headers, "Request-Timestamp");
        var signature = PaymentJson.Header(verification.Headers, "Signature");

        if (clientId is null || requestId is null || timestamp is null || signature is null)
        {
            return false;
        }

        var separator = verification.CallbackSecret.IndexOf('\n');

        if (separator <= 0
            || !PaymentJson.FixedTimeEquals(verification.CallbackSecret[..separator], clientId))
        {
            return false;
        }

        var digest = Convert.ToBase64String(SHA256.HashData(verification.RawBody));
        var expected = Signature(
            clientId,
            requestId,
            timestamp,
            verification.RequestPath,
            digest,
            verification.CallbackSecret[(separator + 1)..]);
        return PaymentJson.FixedTimeEquals(expected, signature);
    }

    internal static string Signature(
        string clientId,
        string requestId,
        string timestamp,
        string path,
        string digest,
        string secretKey) =>
        "HMACSHA256=" + Convert.ToBase64String(
            HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(secretKey),
                Encoding.UTF8.GetBytes(
                    $"Client-Id:{clientId}\nRequest-Id:{requestId}\nRequest-Timestamp:{timestamp}\nRequest-Target:{path}\nDigest:{digest}")));
}

internal sealed class DokuCheckoutClient(HttpClient http)
{
    private const string ProductionEndpoint = "https://api.doku.com/checkout/v1/payment";
    private const string SandboxEndpoint = "https://api-sandbox.doku.com/checkout/v1/payment";
    private const string PaymentPath = "/checkout/v1/payment";

    internal async Task<PaymentChargeResult> CreateCheckoutAsync(
        PaymentChargeRequest request,
        string clientId,
        string secretKey,
        CancellationToken cancellationToken)
    {
        var endpoint = request.Environment == PaymentEnvironments.Production
            ? ProductionEndpoint
            : SandboxEndpoint;
        var amount = decimal.Truncate(request.Amount);
        var methodCode = PaymentMethodCode(request.Method, request.BankCode);
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            order = new
            {
                amount,
                invoice_number = request.Reference,
                currency = request.Currency
            },
            payment = new
            {
                payment_due_date = 60,
                payment_method_types = new[] { methodCode }
            }
        });
        var requestId = Guid.NewGuid().ToString();
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var digest = Convert.ToBase64String(SHA256.HashData(body));
        var signature = DokuPaymentAdapter.Signature(clientId, requestId, timestamp, PaymentPath, digest, secretKey);
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var message = PaymentJson.PostJsonRequest(endpoint, content);
        message.Headers.TryAddWithoutValidation("Client-Id", clientId);
        message.Headers.TryAddWithoutValidation("Request-Id", requestId);
        message.Headers.TryAddWithoutValidation("Request-Timestamp", timestamp);
        message.Headers.TryAddWithoutValidation("Signature", signature);

        return await PaymentJson.SendJsonAsync(
            http,
            message,
            PaymentProviders.Doku,
            root =>
            {
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("response", out var responseElement)
                    || responseElement.ValueKind != JsonValueKind.Object)
                {
                    throw PaymentJson.ProviderUnavailable(PaymentProviders.Doku);
                }

                if (responseElement.TryGetProperty("order", out var orderElement)
                    && orderElement.ValueKind == JsonValueKind.Object
                    && orderElement.TryGetProperty("invoice_number", out var invoiceElement)
                    && invoiceElement.ValueKind == JsonValueKind.String)
                {
                    var invoiceNumber = invoiceElement.GetString()?.Trim();

                    if (!string.IsNullOrEmpty(invoiceNumber)
                        && !string.Equals(invoiceNumber, request.Reference, StringComparison.Ordinal))
                    {
                        throw PaymentJson.ProviderUnavailable(PaymentProviders.Doku);
                    }
                }

                if (!responseElement.TryGetProperty("payment", out var paymentElement)
                    || paymentElement.ValueKind != JsonValueKind.Object)
                {
                    throw PaymentJson.ProviderUnavailable(PaymentProviders.Doku);
                }

                var tokenId = PaymentJson.RequireReference(
                    PaymentJson.OptionalString(paymentElement, "token_id"),
                    PaymentProviders.Doku,
                    rejectControlCharacters: true);
                var redirectUrl = PaymentJson.RequireRedirectUrl(
                    PaymentJson.OptionalString(paymentElement, "url"),
                    AllowedHosts(request.Environment),
                    PaymentProviders.Doku);
                return new PaymentChargeResult(tokenId, redirectUrl);
            },
            cancellationToken);
    }

    private static string PaymentMethodCode(string method, string? bankCode)
    {
        if (method == PaymentMethods.Qris)
        {
            return "QRIS";
        }

        return (bankCode ?? "").Trim().ToLowerInvariant() switch
        {
            "bca" => "VIRTUAL_ACCOUNT_BCA",
            "bni" => "VIRTUAL_ACCOUNT_BNI",
            "bri" => "VIRTUAL_ACCOUNT_BRI",
            "bsi" => "VIRTUAL_ACCOUNT_BANK_SYARIAH_MANDIRI",
            "cimb" => "VIRTUAL_ACCOUNT_BANK_CIMB",
            "danamon" => "VIRTUAL_ACCOUNT_BANK_DANAMON",
            "mandiri" => "VIRTUAL_ACCOUNT_BANK_MANDIRI",
            "permata" => "VIRTUAL_ACCOUNT_BANK_PERMATA",
            "btn" => "VIRTUAL_ACCOUNT_BTN",
            "bnc" => "VIRTUAL_ACCOUNT_BNC",
            "bss" => "VIRTUAL_ACCOUNT_BSS",
            "bjb" => "VIRTUAL_ACCOUNT_BJB",
            "sinarmas" => "VIRTUAL_ACCOUNT_Sinarmas",
            "doku" => "VIRTUAL_ACCOUNT_DOKU",
            _ => throw PaymentMethods.UnsupportedBankCode("bca, bni, bri, bsi, cimb, danamon, mandiri, permata, btn, bnc, bss, bjb, sinarmas, doku")
        };
    }

    private static IReadOnlyList<string> AllowedHosts(string environment) =>
        environment == PaymentEnvironments.Production
            ? ["checkout.doku.com", "jokul.doku.com"]
            : ["sandbox.doku.com"];
}
