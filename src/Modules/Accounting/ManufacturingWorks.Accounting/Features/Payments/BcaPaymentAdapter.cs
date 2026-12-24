using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Accounting;

internal sealed class BcaPaymentAdapter : IPaymentProviderAdapter, IPaymentProviderPublicIdentity, IPaymentProviderCredentialValidator
{
    internal const string BasePath = "/api/v1/integration/payments/bca";
    internal const string TokenPath = BasePath + "/v1.0/access-token/b2b";
    internal const string InquiryPath = BasePath + "/v1.0/transfer-va/inquiry";
    internal const string PaymentPath = BasePath + "/v1.0/transfer-va/payment";
    internal const string ChannelId = "95231";

    private static readonly PaymentProviderDescriptor ProviderDescriptor = new(
        PaymentProviders.Bca,
        "BCA",
        "BCA Virtual Account for Biller host-to-host virtual accounts with inbound SNAP token, inquiry, and payment-flag endpoints.",
        PaymentPath,
        [
            new(
                "companyCode",
                "Company code",
                "BCA Virtual Account company code (partnerServiceId), 1 to 8 digits. SNAP payloads left-pad it to 8 characters.",
                false,
                true,
                8,
                false),
            new(
                "clientId",
                "Client ID",
                "Client identifier BCA sends in X-CLIENT-KEY on access-token requests and that must match on service calls.",
                false,
                true,
                128,
                false),
            new(
                "clientSecret",
                "Client secret",
                "Shared secret BCA uses to sign inquiry and payment calls with HMAC-SHA512.",
                true,
                true,
                256,
                true),
            new(
                "bcaPublicKey",
                "BCA public key",
                "BCA RSA public key in PEM format used to verify X-SIGNATURE on access-token requests. Minimum 2048 bits.",
                false,
                true,
                4096,
                false,
                true),
            new(
                "subCompany",
                "Sub company code",
                "Optional 5-digit BCA product or sub-company code used in inquiry bill details. Defaults to 00000.",
                false,
                false,
                5,
                false),
        ],
        [
            new(
                PaymentMethods.VirtualAccount,
                "Virtual account",
                [
                    new("bca", "BCA"),
                ]),
        ])
    {
        Callbacks =
        [
            new(
                "Endpoint base URL",
                BasePath,
                "Register this base URL with BCA. BCA appends /v1.0/access-token/b2b, /v1.0/transfer-va/inquiry, and /v1.0/transfer-va/payment."),
            new(
                "Access token endpoint",
                TokenPath,
                "BCA requests partner access tokens here with its RSA signature."),
            new(
                "VA inquiry endpoint",
                InquiryPath,
                "BCA inquires about virtual accounts here with SNAP HMAC-SHA512 signatures."),
            new(
                "VA payment endpoint",
                PaymentPath,
                "BCA posts payment flags here with SNAP HMAC-SHA512 signatures."),
        ],
    };

    public PaymentProviderDescriptor Descriptor => ProviderDescriptor;

    public IReadOnlyDictionary<string, string> ReadCredentials(string decrypted) =>
        PaymentProviderCredentials.ParseStored(PaymentProviders.Bca, decrypted);

    public string CallbackSecret(IReadOnlyDictionary<string, string> credentials) =>
        PaymentProviderCredentials.Require(credentials, PaymentProviders.Bca, "clientSecret");

    public PaymentProviderPublicIdentity PublicIdentity(IReadOnlyDictionary<string, string> credentials) =>
        new(
            PaymentProviderCredentials.Require(credentials, PaymentProviders.Bca, "clientId"),
            PaymentProviderCredentials.Require(credentials, PaymentProviders.Bca, "companyCode"));

    public Task<PaymentChargeResult> CreateChargeAsync(
        PaymentChargeRequest request,
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken)
    {
        if (request.Method != PaymentMethods.VirtualAccount)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_PAYMENT_METHOD_UNSUPPORTED,
                "BCA direct collection supports BCA virtual accounts only.",
                new Dictionary<string, string> { ["method"] = "Supported: va." });
        }

        var partnerServiceId = PartnerServiceId(credentials);
        var first = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        var second = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        var customerNo = $"{first}{second}";
        return Task.FromResult(new PaymentChargeResult(partnerServiceId + customerNo, ""));
    }

    public PaymentCallbackEvent ParseCallback(JsonElement body) =>
        throw new Rejection(
            RejectionCodes.ACCOUNTING_PAYMENT_CALLBACK_INVALID,
            "BCA uses dedicated SNAP virtual account endpoints.",
            new Dictionary<string, string> { ["provider"] = PaymentProviders.Bca });

    public bool VerifyCallback(PaymentCallbackVerification verification) => false;

    public void ValidateCredentials(IReadOnlyDictionary<string, string> credentials)
    {
        var companyCode = PaymentProviderCredentials.Require(credentials, PaymentProviders.Bca, "companyCode");

        if (companyCode.Length > 8 || companyCode.Any(ch => !char.IsAsciiDigit(ch)))
        {
            throw PaymentProviderCredentials.InvalidSetting(
                "companyCode",
                "Company code must contain 1 to 8 digits.");
        }

        _ = PaymentProviderCredentials.Require(credentials, PaymentProviders.Bca, "clientId");
        _ = PaymentProviderCredentials.Require(credentials, PaymentProviders.Bca, "clientSecret");

        if (credentials.TryGetValue("subCompany", out var subCompany)
            && !string.IsNullOrWhiteSpace(subCompany)
            && (subCompany.Length != 5 || subCompany.Any(ch => !char.IsAsciiDigit(ch))))
        {
            throw PaymentProviderCredentials.InvalidSetting(
                "subCompany",
                "Sub company code must contain exactly 5 digits.");
        }

        var publicKey = PaymentProviderCredentials.Require(credentials, PaymentProviders.Bca, "bcaPublicKey");

        try
        {
            using var rsa = ImportPublicKey(publicKey);
        }
        catch (CryptographicException)
        {
            throw PaymentProviderCredentials.InvalidSetting(
                "bcaPublicKey",
                "Provide a valid RSA public key in PEM format of at least 2048 bits.");
        }
        catch (FormatException)
        {
            throw PaymentProviderCredentials.InvalidSetting(
                "bcaPublicKey",
                "Provide a valid RSA public key in PEM format of at least 2048 bits.");
        }
    }

    internal static string PartnerServiceId(IReadOnlyDictionary<string, string> credentials)
    {
        var companyCode = PaymentProviderCredentials.Require(credentials, PaymentProviders.Bca, "companyCode");
        return companyCode.PadLeft(8, ' ');
    }

    internal static string SubCompany(IReadOnlyDictionary<string, string> credentials) =>
        credentials.TryGetValue("subCompany", out var subCompany) && !string.IsNullOrWhiteSpace(subCompany)
            ? subCompany
            : "00000";

    internal static RSA ImportPublicKey(string value)
    {
        var rsa = RSA.Create();

        try
        {
            if (value.Contains("PRIVATE KEY", StringComparison.Ordinal))
            {
                throw new CryptographicException();
            }

            if (value.Contains("-----BEGIN", StringComparison.Ordinal))
            {
                rsa.ImportFromPem(value);
            }
            else
            {
                var base64 = new string(value.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
                rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(base64), out _);
            }

            if (rsa.KeySize < 2048)
            {
                throw new CryptographicException();
            }

            return rsa;
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    internal static bool VerifyTokenSignature(string publicKey, string clientId, string timestamp, string signature)
    {
        byte[] signatureBytes;

        try
        {
            signatureBytes = Convert.FromBase64String(signature);
        }
        catch (FormatException)
        {
            return false;
        }

        try
        {
            using var rsa = ImportPublicKey(publicKey);
            return rsa.VerifyData(
                Encoding.UTF8.GetBytes($"{clientId}|{timestamp}"),
                signatureBytes,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
