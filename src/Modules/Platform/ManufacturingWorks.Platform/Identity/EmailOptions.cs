namespace ManufacturingWorks.Platform.Identity;

public sealed class EmailOptions
{
    public string SmtpHost { get; init; } = "";
    public int SmtpPort { get; init; } = 25;
    public string SmtpUsername { get; init; } = "";
    public string SmtpPassword { get; init; } = "";
    public string FromAddress { get; init; } = "";
    public string FromName { get; init; } = "ManufacturingWorks";
    public string WebBaseUrl { get; init; } = "";

    public bool Enabled =>
        !string.IsNullOrWhiteSpace(SmtpHost)
        && !string.IsNullOrWhiteSpace(FromAddress)
        && !string.IsNullOrWhiteSpace(WebBaseUrl);
}
