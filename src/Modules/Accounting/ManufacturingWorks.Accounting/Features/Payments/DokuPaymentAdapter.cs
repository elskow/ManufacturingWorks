using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Accounting;

internal sealed class DokuPaymentAdapter(DokuCheckoutClient client) : IPaymentProviderAdapter
{
    private static readonly PaymentProviderDescriptor ProviderDescriptor = new(
        PaymentProviders.Doku,
        "DOKU",
        "DOKU Checkout hosted payment page for QRIS and virtual accounts.",
        "/api/v1/integration/payments/doku/notification",
        [
            new(
                "clientId",
                "Client ID",
                "DOKU Back Office Client ID used in request headers and callback verification.",
                false,
                true,
                128,
                false),
            new(
                "secretKey",
                "Secret key",
                "DOKU Back Office secret key used for HMAC-SHA256 request signatures and callback verification.",
                true,
                true,
                256,
                true),
        ],
        [
            new(PaymentMethods.Qris, "QRIS", []),
            new(
                PaymentMethods.VirtualAccount,
                "Virtual account",
                [
                    new("bca", "BCA"),
                    new("bni", "BNI"),
                    new("bri", "BRI"),
                    new("bsi", "BSI"),
                    new("cimb", "CIMB"),
                    new("danamon", "Danamon"),
                    new("mandiri", "Mandiri"),
                    new("permata", "Permata"),
                    new("btn", "BTN"),
                    new("bnc", "BNC"),
                    new("bss", "BSS"),
                    new("bjb", "BJB"),
                    new("sinarmas", "Sinarmas"),
                    new("doku", "DOKU"),
                ]),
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
        CancellationToken cancellationToken)
    {
        var clientId = PaymentProviderCredentials.Require(credentials, PaymentProviders.Doku, "clientId");
        var secretKey = PaymentProviderCredentials.Require(credentials, PaymentProviders.Doku, "secretKey");
        return client.CreateCheckoutAsync(request, clientId, secretKey, cancellationToken);
    }

    public PaymentCallbackEvent ParseCallback(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw PaymentJson.CallbackInvalid("A payment notification JSON object is required.", "body");
        }

        var order = PaymentJson.RequiredObject(body, "order");
        var transaction = PaymentJson.RequiredObject(body, "transaction");
        var reference = PaymentJson.RequiredString(order, "invoice_number", 64);
        var amount = PaymentJson.RequiredAmount(order, "amount");
        var status = PaymentJson.RequiredString(transaction, "status", 32).ToUpperInvariant();

        if (status != "SUCCESS")
        {
            return new PaymentCallbackEvent(reference, amount, null, null, null, null, null);
        }

        var transactionId = PaymentJson.OptionalString(transaction, "original_request_id");

        if (transactionId is { Length: > 128 })
        {
            transactionId = transactionId[..128];
        }

        var paidAt = PaymentJson.ParseDate(PaymentJson.OptionalString(transaction, "date"));
        return new PaymentCallbackEvent(
            reference,
            amount,
            null,
            transactionId,
            PaymentInstructionStatuses.Paid,
            paidAt,
            null);
    }

    public bool VerifyCallback(PaymentCallbackVerification verification)
    {
        var clientId = Header(verification.Headers, "Client-Id");
        var requestId = Header(verification.Headers, "Request-Id");
        var timestamp = Header(verification.Headers, "Request-Timestamp");
        var signature = Header(verification.Headers, "Signature");

        if (clientId is null || requestId is null || timestamp is null || signature is null)
        {
            return false;
        }

        var separator = verification.CallbackSecret.IndexOf('\n');

        if (separator <= 0)
        {
            return false;
        }

        var storedClientId = verification.CallbackSecret[..separator];
        var secretKey = verification.CallbackSecret[(separator + 1)..];

        if (!PaymentJson.FixedTimeEquals(storedClientId, clientId))
        {
            return false;
        }

        var digest = Convert.ToBase64String(SHA256.HashData(verification.RawBody));
        var signing = $"Client-Id:{clientId}\nRequest-Id:{requestId}\nRequest-Timestamp:{timestamp}\nRequest-Target:{verification.RequestPath}\nDigest:{digest}";
        var expected = "HMACSHA256=" + Convert.ToBase64String(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(signing)));
        return PaymentJson.FixedTimeEquals(expected, signature);
    }

    private static string? Header(IReadOnlyDictionary<string, string> headers, string name) =>
        headers.TryGetValue(name, out var value) ? value : null;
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
        var payload = new
        {
            order = new
            {
                amount,
                invoice_number = request.Reference,
                currency = request.Currency,
            },
            payment = new
            {
                payment_due_date = 60,
                payment_method_types = new[] { methodCode },
            },
        };
        var body = JsonSerializer.SerializeToUtf8Bytes(payload);
        var requestId = Guid.NewGuid().ToString();
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var digest = Convert.ToBase64String(SHA256.HashData(body));
        var signing = $"Client-Id:{clientId}\nRequest-Id:{requestId}\nRequest-Timestamp:{timestamp}\nRequest-Target:{PaymentPath}\nDigest:{digest}";
        var signature = "HMACSHA256=" + Convert.ToBase64String(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(signing)));

        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
        message.Headers.TryAddWithoutValidation("Client-Id", clientId);
        message.Headers.TryAddWithoutValidation("Request-Id", requestId);
        message.Headers.TryAddWithoutValidation("Request-Timestamp", timestamp);
        message.Headers.TryAddWithoutValidation("Signature", signature);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        message.Content = content;

        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(message, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw PaymentJson.ProviderUnavailable(PaymentProviders.Doku);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw PaymentJson.ProviderUnavailable(PaymentProviders.Doku);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw PaymentJson.ProviderUnavailable(PaymentProviders.Doku);
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;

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

                var tokenId = paymentElement.TryGetProperty("token_id", out var tokenElement)
                    && tokenElement.ValueKind == JsonValueKind.String
                    ? tokenElement.GetString()?.Trim()
                    : null;
                var redirectUrl = paymentElement.TryGetProperty("url", out var urlElement)
                    && urlElement.ValueKind == JsonValueKind.String
                    ? urlElement.GetString()?.Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(tokenId)
                    || tokenId.Length > 256
                    || tokenId.Any(char.IsControl)
                    || string.IsNullOrWhiteSpace(redirectUrl)
                    || redirectUrl.Length > 2048
                    || !Uri.TryCreate(redirectUrl, UriKind.Absolute, out var redirect)
                    || redirect.Scheme != Uri.UriSchemeHttps
                    || !AllowedHosts(request.Environment).Contains(redirect.Host, StringComparer.OrdinalIgnoreCase))
                {
                    throw PaymentJson.ProviderUnavailable(PaymentProviders.Doku);
                }

                return new PaymentChargeResult(tokenId, redirectUrl);
            }
            catch (JsonException)
            {
                throw PaymentJson.ProviderUnavailable(PaymentProviders.Doku);
            }
        }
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
            _ => throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                "The virtual account bank code is not supported by the provider adapter.",
                new Dictionary<string, string>
                {
                    ["bankCode"] = "Supported: bca, bni, bri, bsi, cimb, danamon, mandiri, permata, btn, bnc, bss, bjb, sinarmas, doku.",
                }),
        };
    }

    private static IReadOnlyList<string> AllowedHosts(string environment) =>
        environment == PaymentEnvironments.Production
            ? ["checkout.doku.com", "jokul.doku.com"]
            : ["sandbox.doku.com"];
}
