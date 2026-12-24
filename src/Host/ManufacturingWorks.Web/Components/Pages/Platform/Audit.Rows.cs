using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Audit
{
    private async Task PreviousPageAsync()
    {
        _selectedRecord = null;
        await _page.PreviousAsync();
    }

    private async Task NextPageAsync()
    {
        _selectedRecord = null;
        await _page.NextAsync();
    }

    private async Task PageSizeChangedAsync(int size)
    {
        _pageSize = size;
        _selectedRecord = null;
        await _page.LoadAsync();
    }

    private void OpenDetail(AuditRecord record)
    {
        _selectedRecord = record;
    }

    private void CloseDetail()
    {
        _selectedRecord = null;
    }

    private CursorPage<AuditRecord> CreatePage() =>
        new((cursor, cancellationToken) =>
            Api.GetAsync<Page<AuditRecord>>(BrowsePath(cursor), cancellationToken));

    private string LocalTimestamp(DateTimeOffset? value) =>
        value is null ? "—" : Display.TimestampInZoneWithOffset(value, _timeZoneId);

    private static string UtcTimestamp(DateTimeOffset? value) =>
        value is null ? "—" : Display.Timestamp(value);

    private static string ShortId(Guid? id) =>
        id is null ? "—" : id.Value.ToString("D")[..8];

    private static string ActorLabel(AuditRecord record) =>
        !string.IsNullOrWhiteSpace(record.Actor)
            ? record.Actor
            : !string.IsNullOrWhiteSpace(record.ActorEmail)
                ? record.ActorEmail
                : record.ActorUserId is null ? UiText.T("System") : ShortId(record.ActorUserId);

    private static string LegalEntityLabel(AuditRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.LegalEntityCode) && !string.IsNullOrWhiteSpace(record.LegalEntityName))
        {
            return $"{record.LegalEntityCode} · {record.LegalEntityName}";
        }

        if (!string.IsNullOrWhiteSpace(record.LegalEntityCode))
        {
            return record.LegalEntityCode;
        }

        if (!string.IsNullOrWhiteSpace(record.LegalEntityName))
        {
            return record.LegalEntityName;
        }

        return record.LegalEntityId is null ? UiText.T("Tenant-wide") : ShortId(record.LegalEntityId);
    }

    private static string ScopeLabel(AuditRecord record)
    {
        var scope = string.IsNullOrWhiteSpace(record.ScopeType) ? "—" : HumanizeIdentifier(record.ScopeType);
        return record.ScopeId is { } scopeId ? $"{scope} · {scopeId:D}" : scope;
    }

    private static string RecordTitle(AuditRecord record) =>
        $"{FriendlyEntityType(record.EntityType)} {ShortId(record.EntityId)}";

    private static string DetailAriaLabel(AuditRecord record) =>
        UiText.T("View details for {0} {1}", FriendlyAction(record.Action), FriendlyEntityType(record.EntityType));

    private static string DisplayOrDash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

}
