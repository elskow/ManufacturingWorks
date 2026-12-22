using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.OpenApi;
using ManufacturingWorks.SharedKernel;
using Microsoft.OpenApi;

namespace ManufacturingWorks.Api;

internal sealed class ApiOpenApiOperationTransformer : IOpenApiOperationTransformer
{
    private static readonly string[] ProblemStatusCodes = ["400", "401", "403", "404", "409", "422", "500"];

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        var handler = metadata.OfType<MethodInfo>().FirstOrDefault();
        var tag = TagFor(handler?.DeclaringType?.Assembly.GetName().Name);

        if (tag is not null)
        {
            operation.Tags = new HashSet<OpenApiTagReference>
            {
                new(tag, context.Document)
            };
        }

        operation.OperationId = CreateOperationId(tag, context.Description);

        operation.Parameters ??= new List<IOpenApiParameter>();
        NormalizeQueryParameters(operation.Parameters);
        AddRequestParameters(operation.Parameters, metadata);

        if (!metadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security = new List<OpenApiSecurityRequirement>
            {
                new()
                {
                    [new OpenApiSecuritySchemeReference(ApiOpenApi.AuthScheme, context.Document)] = []
                }
            };
        }
        else
        {
            operation.Security = [];
        }

        operation.Responses ??= new OpenApiResponses();

        foreach (var statusCode in ProblemStatusCodes)
        {
            if (!operation.Responses.ContainsKey(statusCode))
            {
                operation.Responses[statusCode] = new OpenApiResponseReference(
                    ApiOpenApi.ProblemResponseId,
                    context.Document);
            }
        }

        if (operation.Responses.TryGetValue("201", out var created) && created is OpenApiResponse createdResponse)
        {
            createdResponse.Headers ??= new Dictionary<string, IOpenApiHeader>();
            createdResponse.Headers["Location"] = new OpenApiHeader
            {
                Description = "Canonical URI of the created resource.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" }
            };
        }

        var etagHeaders = metadata
            .OfType<ApiResponseHeaderMetadata>()
            .Where(header => header.Kind == ApiResponseHeaderKind.ETag)
            .ToArray();

        if (etagHeaders.Length > 0)
        {
            foreach (var entry in operation.Responses)
            {
                if (!entry.Key.StartsWith("2", StringComparison.Ordinal)
                    || entry.Value is not OpenApiResponse response
                    || !int.TryParse(entry.Key, out var statusCode)
                    || !etagHeaders.Any(header => header.StatusCode is null || header.StatusCode == statusCode))
                {
                    continue;
                }

                response.Headers ??= new Dictionary<string, IOpenApiHeader>();
                response.Headers["ETag"] = new OpenApiHeader
                {
                    Description = "Current version of the returned aggregate.",
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String,
                        Pattern = "^\"\\d{1,9}\"$"
                    }
                };
            }
        }

        return Task.CompletedTask;
    }

    private static void AddRequestParameters(
        IList<IOpenApiParameter> parameters,
        IEnumerable<object> metadata)
    {
        foreach (var parameter in metadata.OfType<ApiParameterMetadata>())
        {
            var openApiParameter = parameter.Kind switch
            {
                ApiParameterKind.Cursor => new OpenApiParameter
                {
                    Name = "cursor",
                    In = ParameterLocation.Query,
                    Description = "Opaque cursor returned by the previous page.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = 512 }
                },
                ApiParameterKind.Limit => new OpenApiParameter
                {
                    Name = "limit",
                    In = ParameterLocation.Query,
                    Description = "The maximum page size is 200.",
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Integer,
                        Minimum = "1",
                        Maximum = "200"
                    }
                },
                ApiParameterKind.IdempotencyKey => new OpenApiParameter
                {
                    Name = "Idempotency-Key",
                    In = ParameterLocation.Header,
                    Required = true,
                    Description = "Stable source identity in the form `<module>:<docType>:<docId>:<version>`.",
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String,
                        MinLength = 8,
                        MaxLength = 200
                    }
                },
                ApiParameterKind.IfMatch => new OpenApiParameter
                {
                    Name = "If-Match",
                    In = ParameterLocation.Header,
                    Required = true,
                    Description = "Current `version` of the aggregate being changed.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Pattern = "^\"\\d{1,9}\"$" }
                },
                _ => null
            };

            if (openApiParameter is not null)
                AddParameter(parameters, openApiParameter);
        }

        foreach (var parameter in metadata.OfType<ApiQueryParameterMetadata>())
        {
            AddParameter(parameters, new OpenApiParameter
            {
                Name = parameter.Name,
                In = ParameterLocation.Query,
                Required = parameter.Required,
                Description = parameter.Description,
                Style = parameter.IsArray ? ParameterStyle.Form : null,
                Explode = !parameter.IsArray,
                Schema = parameter.IsArray
                    ? new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array,
                        MinItems = 1,
                        Items = new OpenApiSchema
                        {
                            Type = QuerySchemaType(parameter.ValueType),
                            Format = parameter.Format
                        }
                    }
                    : new OpenApiSchema
                    {
                        Type = QuerySchemaType(parameter.ValueType),
                        Format = parameter.Format,
                        Minimum = parameter.Minimum
                    }
            });
        }
    }

    private static JsonSchemaType QuerySchemaType(string type) => type switch
    {
        "boolean" => JsonSchemaType.Boolean,
        "integer" => JsonSchemaType.Integer,
        "number" => JsonSchemaType.Number,
        _ => JsonSchemaType.String
    };

    private static void NormalizeQueryParameters(IList<IOpenApiParameter> parameters)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < parameters.Count;)
        {
            if (parameters[index] is OpenApiParameter { In: ParameterLocation.Query, Name: { Length: > 0 } name } parameter)
            {
                parameter.Name = char.ToLowerInvariant(name[0]) + name[1..];

                if (!seen.Add(parameter.Name))
                {
                    parameters.RemoveAt(index);
                    continue;
                }
            }

            index++;
        }
    }

    private static void AddParameter(IList<IOpenApiParameter> parameters, OpenApiParameter parameter)
    {
        var existing = parameters.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, parameter.Name, StringComparison.OrdinalIgnoreCase)
            && candidate.In == parameter.In);

        if (existing is null)
        {
            parameters.Add(parameter);
            return;
        }

        if (existing is not OpenApiParameter current)
            return;

        current.Description = parameter.Description ?? current.Description;
        current.Required = current.Required || parameter.Required;
        current.Schema = parameter.Schema ?? current.Schema;
    }

    private static string? TagFor(string? assemblyName) => assemblyName switch
    {
        "ManufacturingWorks.Platform" => "Platform",
        "ManufacturingWorks.MasterData" => "MasterData",
        "ManufacturingWorks.Inventory" => "Inventory",
        "ManufacturingWorks.Procurement" => "Procurement",
        "ManufacturingWorks.Manufacturing" => "Manufacturing",
        "ManufacturingWorks.Sales" => "Sales",
        "ManufacturingWorks.Quality" => "Quality",
        "ManufacturingWorks.Accounting" => "Accounting",
        "ManufacturingWorks.Reporting" => "Reporting",
        _ => null
    };

    private static string CreateOperationId(string? tag, ApiDescription description)
    {
        var builder = new StringBuilder(description.HttpMethod?.ToLowerInvariant() ?? "operation");
        var path = (description.RelativePath ?? string.Empty).TrimStart('/');

        if (path.StartsWith("api/v1/", StringComparison.Ordinal))
            path = path["api/v1/".Length..];

        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment.StartsWith('{') && segment.EndsWith('}'))
            {
                var parameter = segment[1..^1];
                var constraint = parameter.IndexOf(':');
                if (constraint >= 0)
                    parameter = parameter[..constraint];

                builder.Append("By").Append(ToPascal(parameter));
                continue;
            }

            builder.Append(ToPascal(segment));
        }

        var prefix = tag is null
            ? string.Empty
            : $"{tag.ToLowerInvariant()}.";

        return prefix + builder.ToString();
    }

    private static string ToPascal(string value)
    {
        var builder = new StringBuilder(value.Length);

        foreach (var part in value.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length == 0)
                continue;

            builder.Append(char.ToUpperInvariant(part[0]));
            if (part.Length > 1)
                builder.Append(part[1..]);
        }

        return builder.ToString();
    }
}
