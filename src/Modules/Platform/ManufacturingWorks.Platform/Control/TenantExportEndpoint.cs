using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

internal static class TenantExportEndpoint
{
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static async Task<IResult> Export(
        HttpRequest request,
        HttpContext httpContext,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IEnumerable<ITenantExportContributor> contributors,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand("platform.tenant.export");

        var tenantText = request.Query["tenantId"].ToString().Trim();
        Guid tenantId;

        if (session.IsPlatformOperator)
        {
            if (!Guid.TryParse(tenantText, out tenantId) || tenantId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A platform operator must name the tenant to export.",
                    new Dictionary<string, string> { ["tenantId"] = "Required for a platform session." });
            }
        }
        else
        {
            tenantId = session.RequiredTenantId;

            if (tenantText.Length > 0
                && (!Guid.TryParse(tenantText, out var requested) || requested != tenantId))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tenant matches the identifier.");
            }

            await authorizer.DemandScope("platform.tenant.export", ScopeType.Tenant, tenantId, cancellationToken);
        }

        var tenant = await database.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tenant matches the identifier.");

        var now = DateTimeOffset.UtcNow;
        var orderedContributors = contributors
            .OrderBy(x => x.Module, StringComparer.Ordinal)
            .ToList();
        var exportId = Guid.NewGuid();

        var fileName = $"tenant-export-{tenantId:N}-{now:yyyyMMdd-HHmmss}.zip";
        var tempPath = Path.Combine(Path.GetTempPath(), $"mw-{exportId:N}.zip");

        try
        {
            await using (var file = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                81920,
                FileOptions.None))
            {
                using var archive = new ZipArchive(
                    file,
                    ZipArchiveMode.Create,
                    leaveOpen: true,
                    entryNameEncoding: Encoding.UTF8);
                var sink = new TenantExportSink(archive);

                foreach (var contributor in orderedContributors)
                {
                    await contributor.WriteAsync(tenantId, sink, cancellationToken);
                }

                var entries = sink.Entries.OrderBy(x => x, StringComparer.Ordinal).ToArray();
                await WriteManifestAsync(
                    sink,
                    new
                    {
                        schema = TenantSnapshotExport.SchemaName,
                        exportId,
                        tenantId,
                        exportedAt = now,
                        entryEncoding = "utf-8",
                        tableFormat = "ndjson: one JSON object per line",
                        redactedColumns = TenantSnapshotExport.RedactedColumns,
                        excludedTables = PlatformTenantExportContributor.ExcludedTables.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                        entries,
                        warnings = sink.Warnings.ToArray(),
                    },
                    cancellationToken);
            }

            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ActorUserId = session.UserId,
                ScopeType = "tenant",
                ScopeId = tenantId,
                Action = "tenant.exported",
                EntityType = "Tenant",
                EntityId = tenantId,
                AfterJson = JsonSerializer.Serialize(
                    new
                    {
                        exportId,
                        format = TenantSnapshotExport.SchemaName,
                        modules = orderedContributors.Select(x => x.Module).ToArray(),
                    },
                    ManifestJson),
                CorrelationId = httpContext.TraceIdentifier,
                OccurredAt = now,
            });
            await database.SaveChangesAsync(cancellationToken);

            var download = new FileStream(
                tempPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
            return Results.Stream(download, "application/zip", fileName);
        }
        catch
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (IOException)
            {
            }

            throw;
        }
    }

    private static async Task WriteManifestAsync(
        TenantExportSink sink,
        object manifest,
        CancellationToken cancellationToken)
    {
        await using var stream = await sink.CreateEntryAsync("manifest.json", cancellationToken);
        await JsonSerializer.SerializeAsync(stream, manifest, ManifestJson, cancellationToken);
    }

    private sealed class TenantExportSink(ZipArchive archive) : ITenantExportSink
    {
        private readonly HashSet<string> paths = new(StringComparer.Ordinal);

        internal List<string> Entries { get; } = [];
        internal List<string> Warnings { get; } = [];

        public Task<Stream> CreateEntryAsync(string path, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(path)
                || path.StartsWith('/')
                || path.Contains('\\')
                || path.Split('/').Any(segment => segment is "" or "." or ".."))
            {
                throw new InvalidOperationException("A tenant export entry path must be a relative path inside the archive.");
            }

            if (!paths.Add(path))
            {
                throw new InvalidOperationException($"The tenant export already contains an entry at {path}.");
            }

            Entries.Add(path);
            var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
            return Task.FromResult(entry.Open());
        }

        public void AddWarning(string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Warnings.Add(message.Trim());
            }
        }
    }
}
