using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Platform.Identity;

internal static class PasswordPolicy
{
    public static string Validate(
        string? value,
        string field = "password",
        string? rejectionCode = null)
    {
        if (value is null || value.Length is < 12 or > 256)
        {
            throw new Rejection(
                rejectionCode ?? RejectionCodes.PLATFORM_PASSWORD_POLICY_INVALID,
                "The password must be between 12 and 256 characters.",
                new Dictionary<string, string> { [field] = "Between 12 and 256 characters." });
        }

        return value;
    }
}
