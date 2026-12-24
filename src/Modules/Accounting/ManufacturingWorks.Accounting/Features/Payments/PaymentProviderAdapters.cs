using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Accounting;

internal sealed class MidtransPaymentAdapter(MidtransSnapClient client) : IPaymentProviderAdapter
{
    private static readonly PaymentProviderDescriptor ProviderDescriptor = new(
        PaymentProviders.Midtrans,
        "Midtrans",
        "Midtrans Snap hosted checkout for QRIS and virtual accounts.",
        "/api/v1/integration/payments/midtrans/notification",
        [
            new(
                "serverKey",
                "Server key",
                "Midtrans dashboard server key. Used for Snap API calls and SHA-512 callback verification.",
                true,
                true,
                256,
                false),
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
                    new("permata", "Permata"),
                    new("cimb", "CIMB"),
                    new("danamon", "Danamon"),
                    new("bsi", "BSI"),
                    new("mandiri", "Mandiri"),
                    new("seabank", "SeaBank"),
                    new("saqu", "Saqu"),
                ]),
        ]);

    public PaymentProviderDescriptor Descriptor => ProviderDescriptor;

    public IReadOnlyDictionary<string, string> ReadCredentials(string decrypted) =>
        PaymentProviderCredentials.ParseStored(PaymentProviders.Midtrans, decrypted);

    public string CallbackSecret(IReadOnlyDictionary<string, string> credentials) =>
        PaymentProviderCredentials.Require(credentials, PaymentProviders.Midtrans, "serverKey");

    public Task<PaymentChargeResult> CreateChargeAsync(
        PaymentChargeRequest request,
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken)
    {
        var serverKey = PaymentProviderCredentials.Require(credentials, PaymentProviders.Midtrans, "serverKey");
        return client.CreateSnapAsync(request, serverKey, cancellationToken);
    }

    public PaymentCallbackEvent ParseCallback(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw PaymentJson.CallbackInvalid("A payment notification JSON object is required.", "body");
        }

        var orderId = PaymentJson.RequiredString(body, "order_id", 64);
        var statusCode = PaymentJson.RequiredString(body, "status_code", 16);
        var grossRaw = PaymentJson.RequiredScalar(body, "gross_amount", 64);
        _ = PaymentJson.RequiredString(body, "signature_key", 512);
        var transactionStatus = PaymentJson.RequiredString(body, "transaction_status", 32).ToLowerInvariant();
        var fraudStatus = PaymentJson.OptionalString(body, "fraud_status");
        var providerTransactionId = PaymentJson.OptionalString(body, "transaction_id");
        var grossAmount = ParseAmount(grossRaw);

        if (providerTransactionId is { Length: > 128 })
        {
            providerTransactionId = providerTransactionId[..128];
        }

        var paid = statusCode == "200"
            && transactionStatus is "settlement" or "capture"
            && (fraudStatus is null || string.Equals(fraudStatus, "accept", StringComparison.OrdinalIgnoreCase));

        var targetStatus = transactionStatus switch
        {
            "settlement" or "capture" => paid ? PaymentInstructionStatuses.Paid : PaymentInstructionStatuses.Pending,
            "pending" => PaymentInstructionStatuses.Pending,
            "deny" or "failure" => PaymentInstructionStatuses.Failed,
            "cancel" => PaymentInstructionStatuses.Cancelled,
            "expire" => PaymentInstructionStatuses.Expired,
            _ => null,
        };
        var paidAt = paid
            ? PaymentJson.ParseDate(
                PaymentJson.OptionalString(body, "settlement_time")
                ?? PaymentJson.OptionalString(body, "transaction_time"))
            : null;
        var failureReason = targetStatus is null or PaymentInstructionStatuses.Pending
            ? null
            : $"{transactionStatus}:{statusCode}";

        return new PaymentCallbackEvent(
            orderId,
            grossAmount,
            null,
            providerTransactionId,
            targetStatus,
            paidAt,
            failureReason);
    }

    public bool VerifyCallback(
        JsonElement body,
        IReadOnlyDictionary<string, string> headers,
        string callbackSecret)
    {
        var orderId = PaymentJson.RequiredString(body, "order_id", 64);
        var statusCode = PaymentJson.RequiredString(body, "status_code", 16);
        var grossRaw = PaymentJson.RequiredScalar(body, "gross_amount", 64);
        var signature = PaymentJson.RequiredString(body, "signature_key", 512).ToLowerInvariant();
        var expected = Convert.ToHexString(
            SHA512.HashData(Encoding.UTF8.GetBytes(orderId + statusCode + grossRaw + callbackSecret)))
            .ToLowerInvariant();
        return PaymentJson.FixedTimeEquals(expected, signature);
    }

    private static decimal ParseAmount(string raw)
    {
        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw PaymentJson.CallbackInvalid("gross_amount is not a decimal amount.", "gross_amount");
        }

        return amount;
    }
}

internal sealed class MidtransSnapClient(HttpClient http)
{
    internal async Task<PaymentChargeResult> CreateSnapAsync(
        PaymentChargeRequest request,
        string serverKey,
        CancellationToken cancellationToken)
    {
        var endpoint = request.Environment == PaymentEnvironments.Production
            ? "https://app.midtrans.com/snap/v1/transactions"
            : "https://app.sandbox.midtrans.com/snap/v1/transactions";
        var wholeAmount = decimal.Truncate(request.Amount);
        var name = $"Invoice {request.InvoiceNumber}".Trim();
        var itemName = name.Length > 50 ? name[..50] : name;
        var enabled = EnabledPayments(request.Method, request.BankCode);

        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
        message.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{serverKey}:")));
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Content = JsonContent.Create(new
        {
            transaction_details = new
            {
                order_id = request.Reference,
                gross_amount = wholeAmount,
            },
            item_details = new[]
            {
                new
                {
                    id = request.InvoiceNumber,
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
            throw PaymentJson.ProviderUnavailable(PaymentProviders.Midtrans);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw PaymentJson.ProviderUnavailable(PaymentProviders.Midtrans);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw PaymentJson.ProviderUnavailable(PaymentProviders.Midtrans);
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
                    || !string.Equals(redirect.Host, ExpectedHost(request.Environment), StringComparison.OrdinalIgnoreCase))
                {
                    throw PaymentJson.ProviderUnavailable(PaymentProviders.Midtrans);
                }

                return new PaymentChargeResult(token, redirectUrl);
            }
            catch (JsonException)
            {
                throw PaymentJson.ProviderUnavailable(PaymentProviders.Midtrans);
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
}

internal sealed class XenditPaymentAdapter(XenditSessionClient client) : IPaymentProviderAdapter
{
    private static readonly PaymentProviderDescriptor ProviderDescriptor = new(
        PaymentProviders.Xendit,
        "Xendit",
        "Xendit Payment Sessions hosted checkout for QRIS and virtual accounts.",
        "/api/v1/integration/payments/xendit/notification",
        [
            new(
                "secretKey",
                "Secret API key",
                "Xendit dashboard secret API key for creating payment sessions.",
                true,
                true,
                256,
                false),
            new(
                "callbackToken",
                "Webhook verification token",
                "Token from Xendit dashboard webhook settings, compared with the x-callback-token header.",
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
                    new("mandiri", "Mandiri"),
                    new("permata", "Permata"),
                ]),
        ]);

    public PaymentProviderDescriptor Descriptor => ProviderDescriptor;

    public IReadOnlyDictionary<string, string> ReadCredentials(string decrypted) =>
        PaymentProviderCredentials.ParseStored(PaymentProviders.Xendit, decrypted);

    public string CallbackSecret(IReadOnlyDictionary<string, string> credentials) =>
        PaymentProviderCredentials.Require(credentials, PaymentProviders.Xendit, "callbackToken");

    public Task<PaymentChargeResult> CreateChargeAsync(
        PaymentChargeRequest request,
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken)
    {
        var secretKey = PaymentProviderCredentials.Require(credentials, PaymentProviders.Xendit, "secretKey");
        return client.CreateSessionAsync(request, secretKey, cancellationToken);
    }

    public PaymentCallbackEvent ParseCallback(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw PaymentJson.CallbackInvalid("A payment notification JSON object is required.", "body");
        }

        var eventName = PaymentJson.RequiredString(body, "event", 64);

        if (eventName is not ("payment_session.completed" or "payment_session.expired"))
        {
            throw PaymentJson.CallbackInvalid("event is not a supported payment session event.", "event");
        }

        if (!body.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            throw PaymentJson.CallbackInvalid("data is required.", "data");
        }

        var reference = PaymentJson.RequiredString(data, "reference_id", 64);
        var amount = PaymentJson.RequiredAmount(data, "amount");
        var currency = PaymentJson.OptionalString(data, "currency");
        var status = PaymentJson.RequiredString(data, "status", 32).ToUpperInvariant();
        var sessionId = PaymentJson.OptionalString(data, "payment_session_id");
        var transactionId = PaymentJson.OptionalString(data, "payment_id")
            ?? PaymentJson.OptionalString(data, "payment_request_id");

        if (currency is { Length: > 3 })
        {
            throw PaymentJson.CallbackInvalid("currency is invalid.", "currency");
        }

        if (sessionId is { Length: > 256 })
        {
            throw PaymentJson.CallbackInvalid("payment_session_id is invalid.", "payment_session_id");
        }

        if (transactionId is { Length: > 128 })
        {
            transactionId = transactionId[..128];
        }

        var targetStatus = eventName switch
        {
            "payment_session.completed" when status == "COMPLETED" => PaymentInstructionStatuses.Paid,
            "payment_session.expired" when status == "EXPIRED" => PaymentInstructionStatuses.Expired,
            _ => null,
        };
        var paidAt = targetStatus == PaymentInstructionStatuses.Paid
            ? PaymentJson.ParseDate(PaymentJson.OptionalString(data, "updated"))
                ?? PaymentJson.ParseDate(PaymentJson.OptionalString(body, "created"))
            : null;
        var failureReason = targetStatus == PaymentInstructionStatuses.Expired
            ? $"{eventName}:{status}"
            : null;

        return new PaymentCallbackEvent(
            reference,
            amount,
            string.IsNullOrWhiteSpace(currency) ? null : currency,
            transactionId ?? sessionId,
            targetStatus,
            paidAt,
            failureReason);
    }

    public bool VerifyCallback(
        JsonElement body,
        IReadOnlyDictionary<string, string> headers,
        string callbackSecret)
    {
        var token = headers
            .FirstOrDefault(x => string.Equals(x.Key, "x-callback-token", StringComparison.OrdinalIgnoreCase))
            .Value;

        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        return PaymentJson.FixedTimeEquals(callbackSecret, token);
    }
}

internal sealed class XenditSessionClient(HttpClient http)
{
    private const string SessionsEndpoint = "https://api.xendit.co/sessions";

    internal async Task<PaymentChargeResult> CreateSessionAsync(
        PaymentChargeRequest request,
        string secretKey,
        CancellationToken cancellationToken)
    {
        var amount = decimal.Truncate(request.Amount);
        var channel = ChannelCode(request.Method, request.BankCode);

        using var message = new HttpRequestMessage(HttpMethod.Post, SessionsEndpoint);
        message.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{secretKey}:")));
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Content = JsonContent.Create(new
        {
            reference_id = request.Reference,
            session_type = "PAY",
            mode = "PAYMENT_LINK",
            amount,
            currency = request.Currency,
            country = "ID",
            allow_save_payment_method = "DISABLED",
            locale = "id",
            description = $"Invoice {request.InvoiceNumber}",
            allowed_payment_channels = new[] { channel },
        });

        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(message, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw PaymentJson.ProviderUnavailable(PaymentProviders.Xendit);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw PaymentJson.ProviderUnavailable(PaymentProviders.Xendit);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw PaymentJson.ProviderUnavailable(PaymentProviders.Xendit);
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                var sessionId = root.TryGetProperty("payment_session_id", out var sessionElement)
                    && sessionElement.ValueKind == JsonValueKind.String
                    ? sessionElement.GetString()?.Trim()
                    : null;
                var redirectUrl = root.TryGetProperty("payment_link_url", out var linkElement)
                    && linkElement.ValueKind == JsonValueKind.String
                    ? linkElement.GetString()?.Trim()
                    : null;
                var referenceId = root.TryGetProperty("reference_id", out var refElement)
                    && refElement.ValueKind == JsonValueKind.String
                    ? refElement.GetString()?.Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(sessionId)
                    || sessionId.Length > 256
                    || sessionId.Any(char.IsControl)
                    || (referenceId is not null && referenceId.Length > 0 && referenceId != request.Reference)
                    || string.IsNullOrWhiteSpace(redirectUrl)
                    || redirectUrl.Length > 2048
                    || !Uri.TryCreate(redirectUrl, UriKind.Absolute, out var redirect)
                    || redirect.Scheme != Uri.UriSchemeHttps
                    || !AllowedHosts(request.Environment).Contains(redirect.Host, StringComparer.OrdinalIgnoreCase))
                {
                    throw PaymentJson.ProviderUnavailable(PaymentProviders.Xendit);
                }

                return new PaymentChargeResult(sessionId, redirectUrl);
            }
            catch (JsonException)
            {
                throw PaymentJson.ProviderUnavailable(PaymentProviders.Xendit);
            }
        }
    }

    private static string ChannelCode(string method, string? bankCode)
    {
        if (method == PaymentMethods.Qris)
        {
            return "QRIS";
        }

        return (bankCode ?? "").Trim().ToLowerInvariant() switch
        {
            "bca" => "BCA_VIRTUAL_ACCOUNT",
            "bni" => "BNI_VIRTUAL_ACCOUNT",
            "bri" => "BRI_VIRTUAL_ACCOUNT",
            "bsi" => "BSI_VIRTUAL_ACCOUNT",
            "cimb" => "CIMB_VIRTUAL_ACCOUNT",
            "mandiri" => "MANDIRI_VIRTUAL_ACCOUNT",
            "permata" => "PERMATA_VIRTUAL_ACCOUNT",
            _ => throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                "The virtual account bank code is not supported by the provider adapter.",
                new Dictionary<string, string>
                {
                    ["bankCode"] = "Supported: bca, bni, bri, bsi, cimb, mandiri, permata.",
                }),
        };
    }

    private static IReadOnlyList<string> AllowedHosts(string environment) =>
        environment == PaymentEnvironments.Production
            ? ["checkout.xendit.co", "xen.to"]
            : ["checkout-staging.xendit.co", "dev.xen.to"];
}
