using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Platform.Control;

internal sealed class PlatformTenantExportContributor(
    PlatformDbContext database,
    IConfiguration configuration,
    IHostEnvironment environment) : ITenantExportContributor
{
    internal static readonly IReadOnlySet<string> ExcludedTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "user_sessions",
        "password_reset_tokens",
        "oidc_login_codes",
        "processed_events",
        "outbox_leases",
        "webhook_dispatch_marks",
        "accounting_provisioning_marks",
        "outbox_messages",
        "integration_inbox_messages",
    };

    public string Module => "platform";

    public async Task WriteAsync(Guid tenantId, ITenantExportSink sink, CancellationToken cancellationToken)
    {
        await TenantSnapshotExport.WriteTablesAsync(database, tenantId, Module, sink, ExcludedTables, cancellationToken);

        await TenantSnapshotExport.WriteQueryAsync(
            database,
            tenantId,
            "platform/tenants.ndjson",
            "SELECT to_jsonb(t)::text FROM platform.tenants t WHERE t.id = @tenantId ORDER BY t.id",
            sink,
            cancellationToken);

        await TenantSnapshotExport.WriteQueryAsync(
            database,
            tenantId,
            "platform/users.ndjson",
            """
            SELECT (to_jsonb(u) - ARRAY['password_hash', 'totp_secret', 'last_totp_step'])::text
            FROM platform.users u
            WHERE EXISTS (
                SELECT 1
                FROM platform.memberships m
                WHERE m.tenant_id = @tenantId AND m.user_id = u.id)
            ORDER BY u.id
            """,
            sink,
            cancellationToken);

        await TenantSnapshotExport.WriteQueryAsync(
            database,
            tenantId,
            "platform/external_identities.ndjson",
            """
            SELECT to_jsonb(e)::text
            FROM platform.external_identities e
            WHERE e.user_id IN (
                SELECT m.user_id
                FROM platform.memberships m
                WHERE m.tenant_id = @tenantId)
            ORDER BY e.id
            """,
            sink,
            cancellationToken);

        await TenantSnapshotExport.WriteQueryAsync(
            database,
            tenantId,
            "platform/role_assignments.ndjson",
            """
            SELECT to_jsonb(r)::text
            FROM platform.role_assignments r
            WHERE r.membership_id IN (
                    SELECT m.id
                    FROM platform.memberships m
                    WHERE m.tenant_id = @tenantId)
               OR (r.membership_id IS NULL
                   AND r.user_id IN (
                       SELECT m.user_id
                       FROM platform.memberships m
                       WHERE m.tenant_id = @tenantId))
            ORDER BY r.id
            """,
            sink,
            cancellationToken);

        await WriteAttachmentFilesAsync(tenantId, sink, cancellationToken);
    }

    private async Task WriteAttachmentFilesAsync(
        Guid tenantId,
        ITenantExportSink sink,
        CancellationToken cancellationToken)
    {
        var attachments = await database.Attachments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        if (attachments.Count == 0)
        {
            return;
        }

        var root = AttachmentRoot();

        if (root is null)
        {
            sink.AddWarning("Attachment metadata was exported, but attachment files were omitted because Storage:AttachmentRoot is not configured.");
            return;
        }

        foreach (var attachment in attachments)
        {
            var source = Path.Combine(root, attachment.StorageKey);

            if (!File.Exists(source))
            {
                sink.AddWarning($"Attachment content for {attachment.Id:N} is missing and was not included.");
                continue;
            }

            var fileName = SafeFileName(attachment.FileName);
            var entryPath = $"platform/attachment-files/{attachment.Id:N}/{fileName}";

            try
            {
                await using var entry = await sink.CreateEntryAsync(entryPath, cancellationToken);
                await using var file = File.OpenRead(source);
                await file.CopyToAsync(entry, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                sink.AddWarning($"Attachment content for {attachment.Id:N} could not be read and was not included.");
            }
        }
    }

    private string? AttachmentRoot()
    {
        var configured = configuration["Storage:AttachmentRoot"];

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        return environment.IsDevelopment()
            ? Path.Combine(Path.GetTempPath(), "manufacturingworks-attachments")
            : null;
    }

    private static string SafeFileName(string value)
    {
        var name = Path.GetFileName(value).Trim();
        var sanitized = new string(name
            .Select(character => char.IsControl(character) || character is '/' or '\\' ? '_' : character)
            .ToArray());

        if (sanitized.Length == 0)
        {
            return "attachment";
        }

        return sanitized.Length > 200 ? sanitized[..200] : sanitized;
    }
}
