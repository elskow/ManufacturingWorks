using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;

public sealed class ApiProblem
{
    public ApiProblem(string code, string detail, int status, IReadOnlyDictionary<string, string> fields)
    {
        Code = code;
        Detail = detail;
        Status = status;
        Fields = fields;
    }

    public string Code { get; }

    public string Detail { get; }

    public int Status { get; }

    public IReadOnlyDictionary<string, string> Fields { get; }

    public string Message => string.IsNullOrWhiteSpace(Detail) ? Code : Detail;
}

public sealed record ApiResponse(bool Ok, int Status, ApiProblem? Problem);

public sealed record ApiResponse<T>(bool Ok, int Status, T? Value, ApiProblem? Problem);

public sealed record PageMeta(string? NextCursor, bool HasMore);

public sealed record Page<T>(
    IReadOnlyList<T> Items,
    [property: System.Text.Json.Serialization.JsonPropertyName("page")] PageMeta Meta);

public sealed record RowBatch<T>(IReadOnlyList<T> Rows, bool Truncated);

public sealed record SessionTokens(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt);

public sealed record SessionResponse(
    Guid Id,
    Guid UserId,
    string Scope,
    Guid? TenantId,
    Guid? MembershipId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset IdleExpiresAt,
    SessionTokens Tokens);

public static class ApiJson
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

public static class ApiNull
{
    public static readonly JsonElement Value = JsonSerializer.SerializeToElement<object?>(null);

    public static JsonElement Guid(Guid? value) =>
        value is { } id ? JsonSerializer.SerializeToElement(id) : Value;

    public static JsonElement Date(DateOnly? value) =>
        value is { } date ? JsonSerializer.SerializeToElement(date) : Value;

    public static JsonElement Text(string? value) =>
        value is null ? Value : JsonSerializer.SerializeToElement(value);
}

