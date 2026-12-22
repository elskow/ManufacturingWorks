using Microsoft.AspNetCore.Builder;

namespace ManufacturingWorks.SharedKernel;

public enum ApiParameterKind
{
    Cursor,
    Limit,
    IdempotencyKey,
    IfMatch
}

public sealed record ApiParameterMetadata(ApiParameterKind Kind);

public enum ApiResponseHeaderKind
{
    ETag
}

public sealed record ApiResponseHeaderMetadata(
    ApiResponseHeaderKind Kind,
    int? StatusCode = null);

public sealed record ApiQueryParameterMetadata(
    string Name,
    bool Required = false,
    string? Format = null,
    string? Description = null,
    bool IsArray = false,
    string ValueType = "string",
    string? Minimum = null);

public static class ApiEndpointConventionExtensions
{
    public static RouteHandlerBuilder WithPaging(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(
            new ApiParameterMetadata(ApiParameterKind.Cursor),
            new ApiParameterMetadata(ApiParameterKind.Limit));

    public static RouteHandlerBuilder WithLimit(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new ApiParameterMetadata(ApiParameterKind.Limit));

    public static RouteHandlerBuilder WithIdempotencyKey(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new ApiParameterMetadata(ApiParameterKind.IdempotencyKey));

    public static RouteHandlerBuilder WithIfMatch(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new ApiParameterMetadata(ApiParameterKind.IfMatch));

    public static RouteHandlerBuilder WithETag(this RouteHandlerBuilder builder, int? statusCode = null) =>
        builder.WithMetadata(new ApiResponseHeaderMetadata(ApiResponseHeaderKind.ETag, statusCode));

    public static RouteHandlerBuilder WithQueryParameter(
        this RouteHandlerBuilder builder,
        string name,
        bool required = false,
        string? format = null,
        string? description = null,
        bool array = false,
        string type = "string",
        string? minimum = null) =>
        builder.WithMetadata(new ApiQueryParameterMetadata(name, required, format, description, array, type, minimum));
}
