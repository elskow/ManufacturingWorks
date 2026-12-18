using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class ScopeUsage
{
    internal static async Task EnsureUnusedAsync(
        IEnumerable<IOpenScopeTransactionReader> readers,
        Guid tenantId,
        ScopeType scopeType,
        Guid scopeId,
        CancellationToken cancellationToken)
    {
        var documents = new List<OpenScopeDocument>();

        foreach (var reader in readers)
        {
            documents.AddRange(await reader.FindOpenAsync(tenantId, scopeType, scopeId, cancellationToken));
        }

        if (documents.Count == 0)
        {
            return;
        }

        var labels = documents
            .Select(document =>
                $"{document.Module}:{document.DocumentType}:{(string.IsNullOrWhiteSpace(document.DocumentNumber) ? document.DocumentId.ToString() : document.DocumentNumber)}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        throw new Rejection(
            RejectionCodes.PLATFORM_SCOPE_IN_USE,
            "Open documents still reference the scope.",
            new Dictionary<string, string> { ["documents"] = string.Join(", ", labels) });
    }
}
