using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static class QualityReasonCodes
{
    internal static readonly (string Code, string Description)[] Defaults =
    [
        ("CHARACTERISTIC_FAILED", "Failed inspection characteristic"),
        ("CONTAMINATION", "Contamination"),
        ("DAMAGED", "Damaged goods"),
        ("DIMENSION_OUT", "Dimension out of tolerance"),
        ("SHORT_WEIGHT", "Short weight or quantity"),
        ("TEMPERATURE_DEVIATION", "Temperature deviation"),
        ("VISUAL_DEFECT", "Visual defect"),
        ("WRONG_ITEM", "Wrong item"),
    ];

    internal static async Task EnsureSeededAsync(
        QualityDbContext database,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (await database.QualityReasonCodes
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId, cancellationToken))
        {
            return;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"quality:reason-codes:{tenantId:N}";

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);

        if (!await database.QualityReasonCodes
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId, cancellationToken))
        {
            var now = DateTimeOffset.UtcNow;

            database.QualityReasonCodes.AddRange(Defaults.Select(x => new QualityReasonCode
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Code = x.Code,
                Description = x.Description,
                IsActive = true,
                Version = 1,
                CreatedAt = now,
            }));

            await database.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    internal static string NormalizeCode(string? value, string field)
    {
        var code = Format.Text(
            value,
            field,
            48,
            true,
            RejectionCodes.QUALITY_REASON_CODE_INVALID).ToUpperInvariant();

        if (code.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_REASON_CODE_INVALID,
                "A reason code may contain only letters, digits, underscores, hyphens, and periods.",
                new Dictionary<string, string> { [field] = "Invalid characters." });
        }

        return code;
    }

    internal static async Task RequireActiveAsync(
        QualityDbContext database,
        Guid tenantId,
        string code,
        CancellationToken cancellationToken)
    {
        var active = await database.QualityReasonCodes
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.Code == code && x.IsActive,
                cancellationToken);

        if (!active)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_REASON_CODE_INVALID,
                "The reason code is not in the active tenant catalog.",
                new Dictionary<string, string> { ["reasonCode"] = "Unknown or inactive reason code." });
        }
    }

    internal static QualityReasonCodeView View(QualityReasonCode reasonCode) => new(
        reasonCode.Id,
        reasonCode.Code,
        reasonCode.Description,
        reasonCode.IsActive,
        reasonCode.Version);
}

internal static class QualityReasonCodeEndpoints
{
    internal static async Task<IResult> Get(
        Guid reasonCodeId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        await scopeAuthorizer.DemandScope(QualityPermissions.Read, ScopeType.Tenant, tenantId, cancellationToken);
        await QualityReasonCodes.EnsureSeededAsync(database, tenantId, cancellationToken);

        var reasonCode = await database.QualityReasonCodes
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == reasonCodeId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quality reason code matches the identifier.");

        context.SetVersionHeader(reasonCode.Version);
        return Results.Ok(QualityReasonCodes.View(reasonCode));
    }

    internal static async Task<IResult> Update(
        Guid reasonCodeId,
        UpdateQualityReasonCodeRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        await scopeAuthorizer.DemandScope(QualityPermissions.PlanManage, ScopeType.Tenant, tenantId, cancellationToken);
        await QualityReasonCodes.EnsureSeededAsync(database, tenantId, cancellationToken);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.quality_reason_codes
            WHERE tenant_id = {tenantId} AND id = {reasonCodeId}
            FOR UPDATE
            """,
            cancellationToken);

        var reasonCode = await database.QualityReasonCodes
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == reasonCodeId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quality reason code matches the identifier.");

        request.RequireVersion(reasonCode.Version);

        var description = body.Description is null
            ? reasonCode.Description
            : Format.Text(body.Description, "description", 256, false, RejectionCodes.PLATFORM_SETTING_VALUE_INVALID);
        var isActive = body.IsActive ?? reasonCode.IsActive;

        if (description == reasonCode.Description && isActive == reasonCode.IsActive)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(reasonCode.Version);
            return Results.Ok(QualityReasonCodes.View(reasonCode));
        }

        var updated = reasonCode with
        {
            Description = description,
            IsActive = isActive,
            Version = reasonCode.Version + 1,
        };

        database.Entry(reasonCode).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "QualityReasonCode",
                reasonCode.Id,
                Guid.Empty,
                new { reasonCode.Description, reasonCode.IsActive },
                new { updated.Description, updated.IsActive, updated.Version }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(QualityReasonCodes.View(updated));
    }

    internal static async Task<IResult> List(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        await scopeAuthorizer.DemandScope(QualityPermissions.Read, ScopeType.Tenant, tenantId, cancellationToken);
        await QualityReasonCodes.EnsureSeededAsync(database, tenantId, cancellationToken);
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.QualityReasonCodes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<QualityReasonCodeView>(
            rows.Select(QualityReasonCodes.View).ToList(),
            page));
    }

    internal static async Task<IResult> Create(
        CreateQualityReasonCodeRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        await scopeAuthorizer.DemandScope(QualityPermissions.PlanManage, ScopeType.Tenant, tenantId, cancellationToken);
        var code = QualityReasonCodes.NormalizeCode(body.Code, "code");
        var description = Format.Text(
            body.Description,
            "description",
            256,
            false,
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID);

        await QualityReasonCodes.EnsureSeededAsync(database, tenantId, cancellationToken);

        var exists = await database.QualityReasonCodes
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == code, cancellationToken);

        if (exists)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_CONFLICT,
                "A quality reason code with this code already exists.",
                new Dictionary<string, string> { ["code"] = code });
        }

        var reasonCode = new QualityReasonCode
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Code = code,
            Description = description,
            IsActive = true,
            Version = 1,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        database.QualityReasonCodes.Add(reasonCode);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_CONFLICT,
                "A quality reason code with this code already exists.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry(
                "created",
                "QualityReasonCode",
                reasonCode.Id,
                Guid.Empty,
                null,
                new { reasonCode.Code, reasonCode.Description }),
            cancellationToken);

        context.SetVersionHeader(reasonCode.Version);
        return Results.Created(
            $"/api/v1/quality-reason-codes/{reasonCode.Id}",
            QualityReasonCodes.View(reasonCode));
    }
}
