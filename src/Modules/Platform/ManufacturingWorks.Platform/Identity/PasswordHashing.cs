using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace ManufacturingWorks.Platform.Identity;

public sealed class PasswordHashing
{
    private const string Algorithm = "argon2id";
    private const int Version = 19;
    private const int MemoryKilobytes = 65536;
    private const int Iterations = 3;
    private const int Parallelism = 4;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Derive(password, salt, MemoryKilobytes, Iterations, Parallelism, HashBytes);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"${Algorithm}$v={Version}$m={MemoryKilobytes},t={Iterations},p={Parallelism}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
    }

    public bool Verify(string password, string encoded)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(encoded))
        {
            return false;
        }

        var segments = encoded.Split('$');

        if (segments.Length != 6 || segments[0].Length != 0 || segments[1] != Algorithm || segments[2] != $"v={Version}")
        {
            return false;
        }

        var parameters = segments[3].Split(',');

        if (parameters.Length != 3
            || !TryReadParameter(parameters[0], "m=", out var memoryKilobytes)
            || !TryReadParameter(parameters[1], "t=", out var iterations)
            || !TryReadParameter(parameters[2], "p=", out var parallelism)
            || memoryKilobytes <= 0
            || iterations <= 0
            || parallelism <= 0)
        {
            return false;
        }

        byte[] salt;
        byte[] expected;

        try
        {
            salt = Convert.FromBase64String(segments[4]);
            expected = Convert.FromBase64String(segments[5]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length == 0 || expected.Length == 0)
        {
            return false;
        }

        var actual = Derive(password, salt, memoryKilobytes, iterations, parallelism, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static bool TryReadParameter(string segment, string prefix, out int value)
    {
        value = 0;

        return segment.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(segment.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static byte[] Derive(string password, byte[] salt, int memoryKilobytes, int iterations, int parallelism, int length)
    {
        using var argon2 = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memoryKilobytes,
            Iterations = iterations,
            DegreeOfParallelism = parallelism,
        };

        return argon2.GetBytes(length);
    }
}
