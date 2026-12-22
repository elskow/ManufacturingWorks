using System.Reflection;
using System.Text;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.OpenApi;

namespace ManufacturingWorks.Api;

internal sealed class ApiSchemaReferenceIds
{
    private readonly IReadOnlyDictionary<Type, string> _qualified;

    private ApiSchemaReferenceIds(IReadOnlyDictionary<Type, string> qualified)
    {
        _qualified = qualified;
    }

    internal static ApiSchemaReferenceIds Discover()
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => IsProjectAssembly(assembly.GetName().Name))
            .Distinct()
            .ToArray();

        var types = assemblies
            .SelectMany(ReadableTypes)
            .Where(type => !type.Name.Contains('<', StringComparison.Ordinal))
            .Select(type => type.IsGenericType ? type.GetGenericTypeDefinition() : type)
            .Distinct()
            .ToArray();

        var qualified = new Dictionary<Type, string>();

        foreach (var group in types.GroupBy(SchemaName).Where(group => group.Count() > 1))
        {
            var groupTypes = group.ToArray();
            var modules = groupTypes.Select(ModuleName).ToArray();
            var distinctModules = modules.Distinct(StringComparer.Ordinal).Count() == modules.Length;

            foreach (var type in groupTypes)
                qualified[type] = distinctModules ? ModuleName(type) : QualifiedPrefix(type);
        }

        return new ApiSchemaReferenceIds(qualified);
    }

    internal string? Resolve(JsonTypeInfo typeInfo)
    {
        var type = typeInfo.Type;

        if (!IsProjectAssembly(type.Assembly.GetName().Name))
            return OpenApiOptions.CreateDefaultSchemaReferenceId(typeInfo);

        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        var name = SchemaName(type);

        return _qualified.TryGetValue(definition, out var qualifier)
            ? qualifier + name
            : name;
    }

    private static bool IsProjectAssembly(string? assemblyName) =>
        assemblyName is not null
        && assemblyName.StartsWith("ManufacturingWorks.", StringComparison.Ordinal);

    private static Type[] ReadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(type => type is not null).ToArray()!;
        }
    }

    private static string SchemaName(Type type)
    {
        if (type.IsGenericParameter)
            return type.Name;

        if (type.IsArray)
            return SchemaName(type.GetElementType()!) + "Array";

        var nullable = Nullable.GetUnderlyingType(type);
        if (nullable is not null)
            return SchemaName(nullable) + "Nullable";

        var builder = new StringBuilder();
        if (type.DeclaringType is not null)
            builder.Append(SchemaName(type.DeclaringType));

        var name = type.Name;
        var arity = name.IndexOf('`', StringComparison.Ordinal);
        if (arity >= 0)
            name = name[..arity];

        builder.Append(name);

        if (type.IsGenericType)
        {
            var declaringArgumentCount = type.DeclaringType?.GetGenericArguments().Length ?? 0;
            var arguments = type.GetGenericArguments()[declaringArgumentCount..];

            if (arguments.Length > 0)
                builder.Append("Of").Append(string.Join("And", arguments.Select(SchemaName)));
        }

        return builder.ToString();
    }

    private static string ModuleName(Type type)
    {
        var assemblyName = type.Assembly.GetName().Name ?? string.Empty;
        var prefix = "ManufacturingWorks.";
        var module = assemblyName.StartsWith(prefix, StringComparison.Ordinal)
            ? assemblyName[prefix.Length..]
            : assemblyName;

        return Sanitize(module);
    }

    private static string QualifiedPrefix(Type type)
    {
        var assemblyName = type.Assembly.GetName().Name ?? string.Empty;
        var namespaceName = type.Namespace ?? string.Empty;

        if (namespaceName.StartsWith(assemblyName, StringComparison.Ordinal))
            namespaceName = namespaceName[assemblyName.Length..];
        else if (namespaceName.StartsWith("ManufacturingWorks.", StringComparison.Ordinal))
            namespaceName = namespaceName["ManufacturingWorks.".Length..];

        var qualifier = new StringBuilder(ModuleName(type));

        foreach (var segment in namespaceName.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "Features" or "Shared")
                continue;

            qualifier.Append(Sanitize(segment));
        }

        return qualifier.ToString();
    }

    private static string Sanitize(string value) =>
        string.Concat(value.Where(char.IsLetterOrDigit));
}
