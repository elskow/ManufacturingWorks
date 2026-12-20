using System.Buffers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Platform.Control;

internal static class AttachmentEndpoints
{
    private const long MaximumBytes = 26_214_400;

    private static readonly string[] DefaultAllowlist =
    [
        "application/pdf",
        "image/png",
        "image/jpeg",
    ];

    private static readonly JsonSerializerOptions AuditJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal sealed record AttachmentView(
        Guid Id,
        Guid TenantId,
        string EntityType,
        Guid EntityId,
        string FileName,
        string ContentType,
        long SizeBytes,
        string Checksum,
        Guid? UploadedByUserId,
        DateTimeOffset UploadedAt)
    {
        internal static AttachmentView From(Attachment attachment) => new(
            attachment.Id,
            attachment.TenantId,
            attachment.EntityType,
            attachment.EntityId,
            attachment.FileName,
            attachment.ContentType,
            attachment.SizeBytes,
            attachment.Checksum,
            attachment.UploadedByUserId,
            attachment.UploadedAt);
    }

    internal static async Task<IResult> Upload(
        HttpRequest request,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        ClaimsPrincipal principal,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (!request.HasFormContentType)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                "The request must be multipart/form-data carrying the file, entityType, and entityId.");
        }

        var form = await request.ReadFormAsync(cancellationToken);
        var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
        var entityType = form["entityType"].ToString().Trim();
        var entityIdText = form["entityId"].ToString().Trim();
        var tenantText = form["tenantId"].ToString().Trim();

        if (file is null || file.Length <= 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                "A non-empty file is required.",
                new Dictionary<string, string> { ["file"] = "Required." });
        }

        if (file.Length > MaximumBytes)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_TOO_LARGE,
                $"The attachment exceeds the {MaximumBytes} byte limit.",
                new Dictionary<string, string> { ["file"] = $"At most {MaximumBytes} bytes." });
        }

        if (entityType.Length is 0 or > 64)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                "entityType is required and may not exceed 64 characters.",
                new Dictionary<string, string> { ["entityType"] = "Required, at most 64 characters." });
        }

        if (!Guid.TryParse(entityIdText, out var entityId) || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                "entityId must be a non-empty identifier.",
                new Dictionary<string, string> { ["entityId"] = "Required." });
        }

        var session = principal.Session();
        Guid tenantId;

        if (session.IsPlatformOperator)
        {
            session.Demand("platform.tenant.provision");

            if (!Guid.TryParse(tenantText, out tenantId) || tenantId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                    "A platform operator must name the tenant that owns the attachment.",
                    new Dictionary<string, string> { ["tenantId"] = "Required for a platform session." });
            }

            if (!await database.Tenants.AnyAsync(x => x.Id == tenantId, cancellationToken))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tenant matches the identifier.");
            }
        }
        else
        {
            session.Demand("platform.settings.manage");
            tenantId = session.RequiredTenantId;
            await authorizer.DemandScope("platform.settings.manage", ScopeType.Tenant, tenantId, cancellationToken);

            if (tenantText.Length > 0
                && (!Guid.TryParse(tenantText, out var requested) || requested != tenantId))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No tenant matches the identifier.");
            }
        }

        var contentType = file.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        var settings = await database.TenantSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId, cancellationToken);
        var allowlist = settings?.AttachmentMimeAllowlist is { Length: > 0 } configured
            ? configured
            : DefaultAllowlist;

        if (!allowlist.Any(x => string.Equals(x, contentType, StringComparison.OrdinalIgnoreCase)))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED,
                $"The content type {contentType} is not in the tenant allowlist.",
                new Dictionary<string, string> { ["file"] = "A file type from the tenant allowlist is required." });
        }

        var fileName = Path.GetFileName(file.FileName).Trim();

        if (fileName.Length == 0)
        {
            fileName = "attachment";
        }

        if (fileName.Length > 255)
        {
            fileName = fileName[..255];
        }

        var attachmentId = Guid.NewGuid();
        var storageKey = $"{tenantId:N}/{attachmentId:N}";
        var root = configuration["Storage:AttachmentRoot"]
            ?? Path.Combine(Path.GetTempPath(), "manufacturingworks-attachments");
        var path = Path.Combine(root, storageKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        string checksum;
        long size;

        try
        {
            (checksum, size) = await WriteFileAsync(file, path, cancellationToken);
        }
        catch
        {
            File.Delete(path);
            throw;
        }

        var now = DateTimeOffset.UtcNow;

        var attachment = new Attachment
        {
            Id = attachmentId,
            TenantId = tenantId,
            EntityType = entityType,
            EntityId = entityId,
            FileName = fileName,
            ContentType = contentType,
            SizeBytes = size,
            Checksum = checksum,
            StorageKey = storageKey,
            UploadedByUserId = session.UserId,
            UploadedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            database.Attachments.Add(attachment);
            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ActorUserId = session.UserId,
                ScopeType = "tenant",
                ScopeId = tenantId,
                Action = "created",
                EntityType = "Attachment",
                EntityId = attachmentId,
                AfterJson = JsonSerializer.Serialize(
                    new { attachmentId, entityType, entityId, fileName, contentType, sizeBytes = size, checksum },
                    AuditJson),
                CorrelationId = request.HttpContext.TraceIdentifier,
                OccurredAt = now,
            });

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            File.Delete(path);
            throw;
        }

        return Results.Created($"/api/v1/attachments/{attachmentId}", AttachmentView.From(attachment));
    }

    internal static async Task<IResult> Get(
        Guid attachmentId,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var attachment = await FindAsync(attachmentId, database, principal, cancellationToken);

        return Results.Ok(AttachmentView.From(attachment));
    }

    internal static async Task<IResult> Content(
        Guid attachmentId,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var attachment = await FindAsync(attachmentId, database, principal, cancellationToken);
        var root = configuration["Storage:AttachmentRoot"]
            ?? Path.Combine(Path.GetTempPath(), "manufacturingworks-attachments");
        var path = Path.Combine(root, attachment.StorageKey);

        if (!File.Exists(path))
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The attachment content is no longer stored.");
        }

        return Results.File(path, attachment.ContentType, attachment.FileName, enableRangeProcessing: true);
    }

    private static async Task<Attachment> FindAsync(
        Guid attachmentId,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        var attachment = await database.Attachments
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == attachmentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No attachment matches the identifier.");

        if (!session.IsPlatformOperator && attachment.TenantId != session.RequiredTenantId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No attachment matches the identifier.");
        }

        return attachment;
    }

    private static async Task<(string Checksum, long Size)> WriteFileAsync(
        IFormFile file,
        string path,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var source = file.OpenReadStream();
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81_920, useAsync: true);

        var buffer = ArrayPool<byte>.Shared.Rent(81_920);

        try
        {
            long total = 0;

            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken);

                if (read == 0)
                {
                    break;
                }

                total += read;

                if (total > MaximumBytes)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_ATTACHMENT_TOO_LARGE,
                        $"The attachment exceeds the {MaximumBytes} byte limit.",
                        new Dictionary<string, string> { ["file"] = $"At most {MaximumBytes} bytes." });
                }

                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            var checksum = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();

            return (checksum, total);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
