namespace ManufacturingWorks.Platform;

public sealed class AuthOptions
{
    public string Issuer { get; init; } = "https://manufacturingworks.local";

    public string Audience { get; init; } = "manufacturingworks-api";

    public int AccessTokenMinutes { get; init; } = 15;

    public int RefreshTokenHours { get; init; } = 8;

    public int IdleMinutes { get; init; } = 30;

    public string SigningKey { get; set; } = "";

    public TimeSpan AccessLifetime => TimeSpan.FromMinutes(AccessTokenMinutes);

    public TimeSpan RefreshLifetime => TimeSpan.FromHours(RefreshTokenHours);

    public TimeSpan IdleWindow => TimeSpan.FromMinutes(IdleMinutes);
}
