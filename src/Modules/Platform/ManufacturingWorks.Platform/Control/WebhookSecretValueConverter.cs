using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ManufacturingWorks.Platform.Control;

internal sealed class WebhookSecretValueConverter(IDataProtector? protector)
    : ValueConverter<string, string>(
        value => ProtectValue(protector, value),
        value => UnprotectValue(protector, value))
{
    private static string ProtectValue(IDataProtector? protector, string value) =>
        protector is null ? value : protector.Protect(value);

    private static string UnprotectValue(IDataProtector? protector, string value)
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
