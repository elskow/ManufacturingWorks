using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ManufacturingWorks.MasterData;

internal sealed class TaxRegistrationNumberConverter(IDataProtector? protector)
    : ValueConverter<string, string>(
        value => Protect(protector, value),
        value => Unprotect(protector, value))
{
    private static string Protect(IDataProtector? protector, string value) =>
        protector is null ? value : protector.Protect(value);

    private static string Unprotect(IDataProtector? protector, string value)
    {
        if (protector is null)
        {
            return value;
        }

        try
        {
            return protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            return value;
        }
    }
}
