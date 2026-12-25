using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Accounting;

internal static partial class JournalEntriesEndpoints
{
    private static readonly JsonSerializerOptions ExportJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] ReportMetadata = ["Report", "General ledger journal entries"];

    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IUserDirectory users,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? fiscalPeriodId,
        string? status,
        Guid? sourceDocumentId,
        Guid? sourceDeliveryId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = AccountingRequest.JournalCursorValue(request);
        var entity = RequireLegalEntity(legalEntityId);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = FilteredQuery(
            database,
            tenantId,
            entity,
            fiscalPeriodId,
            status,
            sourceDocumentId,
            sourceDeliveryId);

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.CreatedAt > after.CreatedAt
                || (x.CreatedAt == after.CreatedAt && x.Id > after.Id));
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodeJournalCursor(rows[^1].CreatedAt, rows[^1].Id)
                : null,
            hasMore);

        var views = await JournalEntryViews.BuildManyAsync(database, users, rows, cancellationToken);

        return Results.Ok(new PageView<JournalEntryView>(views, page));
    }

    internal static async Task<IResult> Export(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IUserDirectory users,
        IConfiguration configuration,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? fiscalPeriodId,
        string? status,
        Guid? sourceDocumentId,
        Guid? sourceDeliveryId,
        string? format,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var entity = RequireLegalEntity(legalEntityId);
        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var normalized = string.IsNullOrWhiteSpace(format) ? "json" : format.Trim().ToLowerInvariant();

        if (normalized is not ("json" or "csv"))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "format must be json or csv.",
                new Dictionary<string, string> { ["format"] = "json or csv." });
        }

        var query = FilteredQuery(
            database,
            tenantId,
            entity,
            fiscalPeriodId,
            status,
            sourceDocumentId,
            sourceDeliveryId);
        var entries = await query
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var views = await JournalEntryViews.BuildManyAsync(database, users, entries, cancellationToken);

        if (normalized == "json")
        {
            return Results.Ok(views);
        }

        var content = BuildCsv(tenantId, entity, fiscalPeriodId, status, sourceDocumentId, sourceDeliveryId, views);
        return Results.File(
            Encoding.UTF8.GetBytes(content),
            CsvFormat.ContentType,
            CsvFormat.FileName("general-ledger", "csv", DateTimeOffset.UtcNow));
    }

    private static Guid RequireLegalEntity(Guid? legalEntityId)
    {
        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        return entity;
    }

    private static IQueryable<JournalEntry> FilteredQuery(
        AccountingDbContext database,
        Guid tenantId,
        Guid entity,
        Guid? fiscalPeriodId,
        string? status,
        Guid? sourceDocumentId,
        Guid? sourceDeliveryId)
    {
        var query = database.JournalEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (fiscalPeriodId is { } period)
        {
            query = query.Where(x => x.FiscalPeriodId == period);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!JournalStatuses.All.Contains(status))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status is not a journal status.",
                    new Dictionary<string, string> { ["status"] = "draft or posted." });
            }

            query = query.Where(x => x.Status == status);
        }

        if (sourceDocumentId is { } source)
        {
            query = query.Where(x => x.SourceId == source);
        }

        if (sourceDeliveryId is { } delivery)
        {
            query = query.Where(x => x.SourceDeliveryId == delivery);
        }

        return query;
    }

    private static string BuildCsv(
        Guid tenantId,
        Guid entity,
        Guid? fiscalPeriodId,
        string? status,
        Guid? sourceDocumentId,
        Guid? sourceDeliveryId,
        IReadOnlyList<JournalEntryView> views)
    {
        var metadata = new List<IReadOnlyList<string?>>
        {
            ReportMetadata,
            new[] { "TenantId", tenantId.ToString() },
            new[] { "LegalEntityId", entity.ToString() },
            new[] { "FiscalPeriodId", fiscalPeriodId?.ToString() ?? "" },
            new[] { "Status", status ?? "" },
            new[] { "SourceDocumentId", sourceDocumentId?.ToString() ?? "" },
            new[] { "SourceDeliveryId", sourceDeliveryId?.ToString() ?? "" },
            new[] { "JournalCount", views.Count.ToString(CultureInfo.InvariantCulture) }
        };
        var rows = new List<IReadOnlyList<string?>>();

        foreach (var entry in views)
        {
            if (entry.Lines.Count == 0)
            {
                rows.Add(Row(entry, null));
                continue;
            }

            foreach (var line in entry.Lines)
            {
                rows.Add(Row(entry, line));
            }
        }

        var headers = new[]
        {
            "Number",
            "Status",
            "EventType",
            "EntryDate",
            "Currency",
            "TransactionCurrency",
            "ExchangeRate",
            "AccountCode",
            "LineDescription",
            "Debit",
            "Credit",
            "Dimensions",
            "SourceModule",
            "SourceDocumentType",
            "SourceDocumentId",
            "SourceDocumentNumber",
            "Reason",
            "PostedAt",
            "CorrelationId",
            "ReversesEntryId"
        };
        var builder = new StringBuilder(CsvFormat.Build(["Field", "Value"], metadata));
        builder.Append('\n');
        builder.Append(CsvFormat.Build(headers, rows).TrimStart('\uFEFF'));
        return builder.ToString();
    }

    private static IReadOnlyList<string?> Row(JournalEntryView entry, JournalLineView? line) =>
    [
        entry.DocumentNumber,
        entry.Status,
        entry.EventType,
        entry.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        entry.Currency,
        entry.TransactionCurrency,
        entry.ExchangeRate.ToString(CultureInfo.InvariantCulture),
        line?.AccountCode ?? "",
        line?.Description ?? "",
        line?.Debit.Amount ?? "",
        line?.Credit.Amount ?? "",
        line is null || line.Dimensions.Count == 0
            ? ""
            : JsonSerializer.Serialize(line.Dimensions, ExportJsonOptions),
        entry.Source.Module,
        entry.Source.DocumentType,
        entry.Source.DocumentId.ToString(),
        entry.Source.DocumentNumber ?? "",
        entry.Reason ?? "",
        entry.PostedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "",
        entry.CorrelationId ?? "",
        entry.ReversesEntryId?.ToString() ?? ""
    ];
}
