using System.Buffers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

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
        IEnumerable<IAttachmentEntityValidator> validators,
        ClaimsPrincipal principal,
        IConfiguration configuration,
        IHostEnvironment environment,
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

        var validator = validators.FirstOrDefault(candidate => candidate.Supports(entityType))
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                $"Unsupported attachment entity type: {entityType}.",
                new Dictionary<string, string> { ["entityType"] = "A supported entity type is required." });

        if (await validator.ResolveAsync(tenantId, entityType, entityId, cancellationToken) is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                "The referenced entity does not exist in this tenant.",
                new Dictionary<string, string> { ["entityId"] = "An existing entity in this tenant is required." });
        }

        var contentType = file.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        var settings = await database.TenantSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId, cancellationToken);
        var allowlist = settings?.AttachmentMimeAllowlist is { Length: > 0 } configured
            ? configured
            : DefaultAllowlist;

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
        var root = AttachmentRoot(configuration, environment);
        var path = Path.Combine(root, storageKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        string checksum;
        long size;
        string storedContentType;

        try
        {
            string? sniffed;
            (checksum, size, sniffed) = await WriteFileAsync(file, path, cancellationToken);
            storedContentType = ResolveStoredContentType(contentType, sniffed, allowlist);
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
            ContentType = storedContentType,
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
                    new { attachmentId, entityType, entityId, fileName, contentType = storedContentType, sizeBytes = size, checksum },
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

    internal static async Task<IResult> ListByEntity(
        HttpRequest request,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IEnumerable<IAttachmentEntityValidator> validators,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.IsPlatformOperator
            ? RequiredTenantQueryGuid(request.Query["tenantId"])
            : session.RequiredTenantId;

        var entityType = request.Query["entityType"].ToString().Trim();
        var entityIdText = request.Query["entityId"].ToString().Trim();

        if (entityType.Length is 0 or > 64 || !Guid.TryParse(entityIdText, out var entityId) || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                "entityType and a non-empty entityId are required.",
                new Dictionary<string, string> { ["entityType"] = "Required.", ["entityId"] = "Required." });
        }

        var validator = validators.FirstOrDefault(candidate => candidate.Supports(entityType))
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                $"Unsupported attachment entity type: {entityType}.",
                new Dictionary<string, string> { ["entityType"] = "A supported entity type is required." });

        var scope = await validator.ResolveAsync(tenantId, entityType, entityId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No entity matches the identifier.");

        await authorizer.DemandScope(
            "platform.settings.manage",
            ParseScopeType(scope.ScopeType),
            scope.ScopeId,
            cancellationToken);

        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.Attachments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.EntityType == entityType && x.EntityId == entityId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var views = items.Select(AttachmentView.From).ToList();
        var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

        return Results.Ok(new PageView<AttachmentView>(views, page));
    }

    private static Guid RequiredTenantQueryGuid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Guid.TryParse(value, out var id) || id == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                "A platform operator must name the tenant that owns the attachments.",
                new Dictionary<string, string> { ["tenantId"] = "Required for a platform session." });
        }

        return id;
    }

    internal static async Task<IResult> Get(
        Guid attachmentId,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IEnumerable<IAttachmentEntityValidator> validators,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var attachment = await FindAsync(attachmentId, database, authorizer, validators, principal, cancellationToken);

        return Results.Ok(AttachmentView.From(attachment));
    }

    internal static async Task<IResult> Content(
        Guid attachmentId,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IEnumerable<IAttachmentEntityValidator> validators,
        ClaimsPrincipal principal,
        IConfiguration configuration,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var attachment = await FindAsync(attachmentId, database, authorizer, validators, principal, cancellationToken);
        var root = AttachmentRoot(configuration, environment);
        var path = Path.Combine(root, attachment.StorageKey);

        if (!File.Exists(path))
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The attachment content is no longer stored.");
        }

        return Results.File(path, attachment.ContentType, attachment.FileName, enableRangeProcessing: true);
    }

    internal static async Task<IResult> Delete(
        Guid attachmentId,
        HttpRequest request,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IEnumerable<IAttachmentEntityValidator> validators,
        ClaimsPrincipal principal,
        IConfiguration configuration,
        IHostEnvironment environment,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var attachment = await database.Attachments
            .FirstOrDefaultAsync(x => x.Id == attachmentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No attachment matches the identifier.");

        if (!session.IsPlatformOperator && attachment.TenantId != session.RequiredTenantId)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No attachment matches the identifier.");
        }

        var validator = validators.FirstOrDefault(candidate => candidate.Supports(attachment.EntityType))
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_INVALID,
                $"Unsupported attachment entity type: {attachment.EntityType}.");

        var scope = await validator.ResolveAsync(
            attachment.TenantId,
            attachment.EntityType,
            attachment.EntityId,
            cancellationToken);

        if (session.IsPlatformOperator)
        {
            session.Demand("platform.tenant.provision");
        }
        else
        {
            await authorizer.DemandScope(
                "platform.settings.manage",
                scope is null ? ScopeType.Tenant : ParseScopeType(scope.ScopeType),
                scope?.ScopeId ?? attachment.TenantId,
                cancellationToken);
        }

        if (scope is not { CanDelete: true })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_NOT_DRAFT,
                "Attachments can only be deleted while the owning document is in draft.",
                new Dictionary<string, string> { ["entityType"] = attachment.EntityType });
        }

        var path = Path.Combine(AttachmentRoot(configuration, environment), attachment.StorageKey);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            database.Attachments.Remove(attachment);
            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = attachment.TenantId,
                LegalEntityId = scope.ScopeType == "legal_entity" ? scope.ScopeId : null,
                ActorUserId = session.UserId,
                ScopeType = scope.ScopeType,
                ScopeId = scope.ScopeId,
                Action = "deleted",
                EntityType = "Attachment",
                EntityId = attachment.Id,
                BeforeJson = JsonSerializer.Serialize(
                    new
                    {
                        attachmentId = attachment.Id,
                        entityType = attachment.EntityType,
                        entityId = attachment.EntityId,
                        fileName = attachment.FileName,
                        contentType = attachment.ContentType,
                        sizeBytes = attachment.SizeBytes,
                        checksum = attachment.Checksum,
                        uploadedByUserId = attachment.UploadedByUserId,
                        uploadedAt = attachment.UploadedAt,
                    },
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
            throw;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            loggerFactory.CreateLogger("ManufacturingWorks.Platform.AttachmentDeletion")
                .LogWarning(exception, "Attachment {AttachmentId} was deleted but its content file could not be removed.", attachmentId);
        }

        return Results.NoContent();
    }

    private static async Task<Attachment> FindAsync(
        Guid attachmentId,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IEnumerable<IAttachmentEntityValidator> validators,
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

        if (!session.IsPlatformOperator)
        {
            var validator = validators.FirstOrDefault(candidate => candidate.Supports(attachment.EntityType));
            var scope = validator is null
                ? null
                : await validator.ResolveAsync(attachment.TenantId, attachment.EntityType, attachment.EntityId, cancellationToken);

            await authorizer.DemandScope(
                "platform.settings.manage",
                scope is null ? ScopeType.Tenant : ParseScopeType(scope.ScopeType),
                scope?.ScopeId ?? attachment.TenantId,
                cancellationToken);
        }

        return attachment;
    }

    private static ScopeType ParseScopeType(string value) => value switch
    {
        "organization" => ScopeType.Organization,
        "legal_entity" => ScopeType.LegalEntity,
        "facility" => ScopeType.Facility,
        "warehouse" => ScopeType.Warehouse,
        "storage_location" => ScopeType.StorageLocation,
        _ => ScopeType.Tenant,
    };

    private static string AttachmentRoot(IConfiguration configuration, IHostEnvironment environment)
    {
        var configured = configuration["Storage:AttachmentRoot"];

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        if (environment.IsDevelopment())
        {
            return Path.Combine(Path.GetTempPath(), "manufacturingworks-attachments");
        }

        throw new InvalidOperationException("Storage:AttachmentRoot must be configured outside Development.");
    }

    private static string ResolveStoredContentType(
        string declaredContentType,
        string? sniffedContentType,
        IReadOnlyList<string> allowlist)
    {
        string stored;

        if (sniffedContentType is not null)
        {
            stored = sniffedContentType;
        }
        else if (declaredContentType is "image/png" or "image/jpeg" or "application/pdf")
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED,
                "The file bytes do not match the declared content type.",
                new Dictionary<string, string> { ["file"] = "The file content does not match its declared type." });
        }
        else
        {
            stored = declaredContentType;
        }

        if (!allowlist.Any(x => string.Equals(x, stored, StringComparison.OrdinalIgnoreCase)))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_ATTACHMENT_TYPE_NOT_ALLOWED,
                $"The content type {stored} is not in the tenant allowlist.",
                new Dictionary<string, string> { ["file"] = "A file type from the tenant allowlist is required." });
        }

        return stored;
    }

    private static string? SniffContentType(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 8
            && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
            && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
        {
            return "image/png";
        }

        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (header.Length >= 5
            && header[0] == (byte)'%' && header[1] == (byte)'P' && header[2] == (byte)'D'
            && header[3] == (byte)'F' && header[4] == (byte)'-')
        {
            return "application/pdf";
        }

        return null;
    }

    private static async Task<(string Checksum, long Size, string? SniffedContentType)> WriteFileAsync(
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
            byte[]? header = null;

            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken);

                if (read == 0)
                {
                    break;
                }

                header ??= buffer.AsSpan(0, Math.Min(read, 8)).ToArray();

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

            return (checksum, total, header is null ? null : SniffContentType(header));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
