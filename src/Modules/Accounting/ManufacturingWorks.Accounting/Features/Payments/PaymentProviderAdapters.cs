using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ManufacturingWorks.Accounting;

internal sealed class MidtransPaymentAdapter(MidtransSnapClient client) : IPaymentProviderAdapter
{
    private static readonly PaymentProviderDescriptor ProviderDescriptor = new(
        PaymentProviders.Midtrans,
        "Midtrans",
        "Midtrans Snap hosted checkout for QRIS and virtual accounts.",
        "/api/v1/integration/payments/midtrans/notification",
        [
            PaymentProviderDefinition.Field(
                "serverKey", "Server key",
                "Midtrans dashboard server key. Used for Snap API calls and SHA-512 callback verification.",
                true, true, 256)
        ],
        [
            PaymentProviderDefinition.Qris(),
            PaymentProviderDefinition.VirtualAccount(
                ("bca", "BCA"), ("bni", "BNI"), ("bri", "BRI"), ("permata", "Permata"), ("cimb", "CIMB"),
                ("danamon", "Danamon"), ("bsi", "BSI"), ("mandiri", "Mandiri"), ("seabank", "SeaBank"),
                ("saqu", "Saqu"))
        ]);

    public PaymentProviderDescriptor Descriptor => ProviderDescriptor;

    public IReadOnlyDictionary<string, string> ReadCredentials(string decrypted) =>
        PaymentProviderCredentials.ParseStored(PaymentProviders.Midtrans, decrypted);

    public string CallbackSecret(IReadOnlyDictionary<string, string> credentials) =>
        PaymentProviderCredentials.Require(credentials, PaymentProviders.Midtrans, "serverKey");

    public Task<PaymentChargeResult> CreateChargeAsync(
        PaymentChargeRequest request,
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken) =>
        client.CreateSnapAsync(
            request,
            PaymentProviderCredentials.Require(credentials, PaymentProviders.Midtrans, "serverKey"),
            cancellationToken);

    public PaymentCallbackEvent ParseCallback(JsonElement body)
    {
        var (orderId, statusCode, grossRaw, _) = ReadFields(body);
        var transactionStatus = PaymentJson.RequiredString(body, "transaction_status", 32).ToLowerInvariant();
        var fraudStatus = PaymentJson.OptionalString(body, "fraud_status");
        var providerTransactionId = PaymentJson.Truncate(PaymentJson.OptionalString(body, "transaction_id"), 128);
        var grossAmount = PaymentJson.ParseAmount(grossRaw, "gross_amount");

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
            _ => null
        };
        var paidAt = paid
            ? PaymentJson.ParseDate(
                PaymentJson.OptionalString(body, "settlement_time")
                ?? PaymentJson.OptionalString(body, "transaction_time"))
            : null;
        var failureReason = targetStatus is null or PaymentInstructionStatuses.Pending
            ? null
            : $"{transactionStatus}:{statusCode}";

        return new PaymentCallbackEvent(orderId, grossAmount, null, providerTransactionId, targetStatus, paidAt, failureReason);
    }

    public bool VerifyCallback(PaymentCallbackVerification verification)
    {
        var (orderId, statusCode, grossRaw, signature) = ReadFields(verification.Body);
        var expected = Convert.ToHexString(
            SHA512.HashData(Encoding.UTF8.GetBytes(orderId + statusCode + grossRaw + verification.CallbackSecret)))
            .ToLowerInvariant();
        return PaymentJson.FixedTimeEquals(expected, signature.ToLowerInvariant());
    }

    private static (string OrderId, string StatusCode, string GrossRaw, string Signature) ReadFields(JsonElement body)
    {
        PaymentJson.RequireObject(body);
        return (
            PaymentJson.RequiredString(body, "order_id", 64),
            PaymentJson.RequiredString(body, "status_code", 16),
            PaymentJson.RequiredScalar(body, "gross_amount", 64),
            PaymentJson.RequiredString(body, "signature_key", 512));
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
        var itemName = PaymentJson.Truncate($"Invoice {request.InvoiceNumber}".Trim(), 50);
        var enabled = EnabledPayments(request.Method, request.BankCode);

        using var message = PaymentJson.PostJsonRequest(
            endpoint,
            JsonContent.Create(new
            {
                transaction_details = new
                {
                    order_id = request.Reference,
                    gross_amount = wholeAmount
                },
                item_details = new[]
                {
                    new
                    {
                        id = request.InvoiceNumber,
                        price = wholeAmount,
                        quantity = 1,
                        name = itemName
                    }
                },
                enabled_payments = enabled
            }),
            serverKey);

        return await PaymentJson.SendJsonAsync(
            http,
            message,
            PaymentProviders.Midtrans,
            root =>
            {
                var token = PaymentJson.RequireReference(
                    PaymentJson.OptionalString(root, "token"),
                    PaymentProviders.Midtrans);
                var redirectUrl = PaymentJson.RequireRedirectUrl(
                    PaymentJson.OptionalString(root, "redirect_url"),
                    [ExpectedHost(request.Environment)],
                    PaymentProviders.Midtrans);
                return new PaymentChargeResult(token, redirectUrl);
            },
            cancellationToken);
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
            _ => throw PaymentMethods.UnsupportedBankCode("bca, bni, bri, permata, cimb, danamon, bsi, mandiri, seabank, saqu")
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
            PaymentProviderDefinition.Field(
                "secretKey", "Secret API key",
                "Xendit dashboard secret API key for creating payment sessions.",
                true, true, 256),
            PaymentProviderDefinition.Field(
                "callbackToken", "Webhook verification token",
                "Token from Xendit dashboard webhook settings, compared with the x-callback-token header.",
                true, true, 256, allowColon: true)
        ],
        [
            PaymentProviderDefinition.Qris(),
            PaymentProviderDefinition.VirtualAccount(
                ("bca", "BCA"), ("bni", "BNI"), ("bri", "BRI"), ("bsi", "BSI"),
                ("cimb", "CIMB"), ("mandiri", "Mandiri"), ("permata", "Permata"))
        ]);

    public PaymentProviderDescriptor Descriptor => ProviderDescriptor;

    public IReadOnlyDictionary<string, string> ReadCredentials(string decrypted) =>
        PaymentProviderCredentials.ParseStored(PaymentProviders.Xendit, decrypted);

    public string CallbackSecret(IReadOnlyDictionary<string, string> credentials) =>
        PaymentProviderCredentials.Require(credentials, PaymentProviders.Xendit, "callbackToken");

    public Task<PaymentChargeResult> CreateChargeAsync(
        PaymentChargeRequest request,
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken) =>
        client.CreateSessionAsync(
            request,
            PaymentProviderCredentials.Require(credentials, PaymentProviders.Xendit, "secretKey"),
            cancellationToken);

    public PaymentCallbackEvent ParseCallback(JsonElement body)
    {
        PaymentJson.RequireObject(body);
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

        transactionId = PaymentJson.Truncate(transactionId, 128);

        var targetStatus = eventName switch
        {
            "payment_session.completed" when status == "COMPLETED" => PaymentInstructionStatuses.Paid,
            "payment_session.expired" when status == "EXPIRED" => PaymentInstructionStatuses.Expired,
            _ => null
        };
        var paidAt = targetStatus == PaymentInstructionStatuses.Paid
            ? PaymentJson.ParseDate(PaymentJson.OptionalString(data, "updated"))
                ?? PaymentJson.ParseDate(PaymentJson.OptionalString(body, "created"))
            : null;
        var failureReason = targetStatus == PaymentInstructionStatuses.Expired
            ? $"{eventName}:{status}"
            : null;

        return new PaymentCallbackEvent(
            reference, amount, string.IsNullOrWhiteSpace(currency) ? null : currency,
            transactionId ?? sessionId, targetStatus, paidAt, failureReason);
    }

    public bool VerifyCallback(PaymentCallbackVerification verification)
    {
        var token = PaymentJson.Header(verification.Headers, "x-callback-token");
        return !string.IsNullOrEmpty(token)
            && PaymentJson.FixedTimeEquals(verification.CallbackSecret, token);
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

        using var message = PaymentJson.PostJsonRequest(
            SessionsEndpoint,
            JsonContent.Create(new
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
                allowed_payment_channels = new[] { channel }
            }),
            secretKey);

        return await PaymentJson.SendJsonAsync(
            http,
            message,
            PaymentProviders.Xendit,
            root =>
            {
                var sessionId = PaymentJson.RequireReference(
                    PaymentJson.OptionalString(root, "payment_session_id"),
                    PaymentProviders.Xendit,
                    rejectControlCharacters: true);
                var referenceId = PaymentJson.OptionalString(root, "reference_id");

                if (referenceId is { Length: > 0 }
                    && !string.Equals(referenceId, request.Reference, StringComparison.Ordinal))
                {
                    throw PaymentJson.ProviderUnavailable(PaymentProviders.Xendit);
                }

                var redirectUrl = PaymentJson.RequireRedirectUrl(
                    PaymentJson.OptionalString(root, "payment_link_url"),
                    AllowedHosts(request.Environment),
                    PaymentProviders.Xendit);
                return new PaymentChargeResult(sessionId, redirectUrl);
            },
            cancellationToken);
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
            _ => throw PaymentMethods.UnsupportedBankCode("bca, bni, bri, bsi, cimb, mandiri, permata")
        };
    }

    private static IReadOnlyList<string> AllowedHosts(string environment) =>
        environment == PaymentEnvironments.Production
            ? ["checkout.xendit.co", "xen.to"]
            : ["checkout-staging.xendit.co", "dev.xen.to"];
}
