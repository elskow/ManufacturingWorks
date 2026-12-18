using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ManufacturingWorks.Platform.Identity;

internal static class Totp
{
    internal const string Issuer = "ManufacturingWorks";
    private const int Digits = 6;
    private const int PeriodSeconds = 30;
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    internal static string GenerateSecret() => Base32Encode(RandomNumberGenerator.GetBytes(20));

    internal static string OtpauthUri(string account, string secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(Issuer)}:{Uri.EscapeDataString(account)}"
        + $"?secret={secret}&issuer={Uri.EscapeDataString(Issuer)}&algorithm=SHA1&digits={Digits}&period={PeriodSeconds}";

    internal static bool TryVerify(
        string secret,
        string? code,
        DateTimeOffset now,
        long? lastUsedStep,
        out long matchedStep)
    {
        matchedStep = 0;
        var normalized = code?.Trim() ?? "";

        if (normalized.Length != Digits || !normalized.All(char.IsAsciiDigit))
        {
            return false;
        }

        if (!TryBase32Decode(secret, out var key) || key.Length == 0)
        {
            return false;
        }

        var currentStep = now.ToUnixTimeSeconds() / PeriodSeconds;

        for (var offset = -1; offset <= 1; offset++)
        {
            var step = currentStep + offset;

            if (step < 0)
            {
                continue;
            }

            var expected = Compute(key, step);

            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(expected),
                    Encoding.ASCII.GetBytes(normalized)))
            {
                continue;
            }

            if (lastUsedStep is { } used && step <= used)
            {
                return false;
            }

            matchedStep = step;
            return true;
        }

        return false;
    }

    private static string Compute(byte[] key, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);

        using var hmac = new HMACSHA1(key);
        var hash = hmac.ComputeHash(counter.ToArray());
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);
        var value = binary % 1_000_000;

        return value.ToString("D6", CultureInfo.InvariantCulture);
    }

    private static string Base32Encode(byte[] data)
    {
        var builder = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;

        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;

            while (bits >= 5)
            {
                bits -= 5;
                builder.Append(Alphabet[(buffer >> bits) & 31]);
            }

            buffer &= (1 << bits) - 1;
        }

        if (bits > 0)
        {
            builder.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return builder.ToString();
    }

    private static bool TryBase32Decode(string value, out byte[] bytes)
    {
        var clean = value.Trim().TrimEnd('=').ToUpperInvariant();
        var output = new List<byte>(clean.Length * 5 / 8);
        var buffer = 0;
        var bits = 0;

        foreach (var character in clean)
        {
            var index = Alphabet.IndexOf(character);

            if (index < 0)
            {
                bytes = [];
                return false;
            }

            buffer = (buffer << 5) | index;
            bits += 5;

            if (bits >= 8)
            {
                bits -= 8;
                output.Add((byte)((buffer >> bits) & 0xFF));
                buffer &= (1 << bits) - 1;
            }
        }

        bytes = output.ToArray();
        return bytes.Length > 0;
    }
}
