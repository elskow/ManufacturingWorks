using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> BelowMinimumStock(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? itemId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var reportDate = ReportScope.AsOfOrFallback(asOf);

        BelowMinimumStockReport Build(IReadOnlyList<BelowMinimumStockRow> rows) =>
            new(
                ReportScope.Envelope(
                    session.RequiredTenantId,
                    entities,
                    "Inventory",
                    reportDate,
                    rows.Count),
                reportDate,
                rows);

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(Build([]), [scope.RequestedEntityId]);
        }

        var entity = scope.Entity;
        reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        await ReportScope.ValidateFiltersAsync(
            database,
            session.RequiredTenantId,
            [entity.LegalEntityId],
            null,
            itemId,
            null,
            null,
            null,
            null,
            cancellationToken);
        var (_, asOfExclusive) = ReportTime.UtcDay(reportDate, entity.TimeZone);
        var entries = await BelowMinimumEntriesAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            asOfExclusive,
            itemId,
            cancellationToken);
        var rows = entries
            .Select(entry =>
            {
                var shortfall = Amounts.RoundQuantity(entry.SafetyStockQuantity - entry.OnHandQuantity);
                var percentage = entry.SafetyStockQuantity > 0m
                    ? ReportFormat.RoundPercent(shortfall * 100m / entry.SafetyStockQuantity)
                    : (decimal?)null;

                return new BelowMinimumStockRow(
                    entity.LegalEntityId,
                    entry.ItemId,
                    entry.ItemCode,
                    entry.ItemName,
                    entry.ItemCategoryId,
                    entry.Uom,
                    ReportFormat.Quantity(entry.OnHandQuantity, entry.Uom),
                    ReportFormat.Quantity(entry.SafetyStockQuantity, entry.Uom),
                    ReportFormat.Quantity(shortfall, entry.Uom),
                    percentage);
            })
            .ToList();

        return Results.Ok(Build(rows));
    }

    private static async Task<List<BelowMinimumEntry>> BelowMinimumEntriesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset asOfExclusive,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        var sql =
            """
            WITH on_hand AS (
                SELECT e.item_id, COALESCE(SUM(e.quantity), 0) AS quantity
                FROM inventory.stock_ledger_entries e
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.posted_at < @asOfExclusive
                  AND e.stock_status IN ('available', 'quality_hold', 'blocked')
                  AND e.reversal_of_entry_id IS NULL
                  AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                GROUP BY e.item_id
            )
            SELECT ics.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''), i.category_id,
                   COALESCE(i.base_uom_code, ''), ics.safety_stock_quantity,
                   COALESCE(oh.quantity, 0)
            FROM masterdata.item_company_settings ics
            JOIN masterdata.items i ON i.id = ics.item_id AND i.tenant_id = ics.tenant_id
            LEFT JOIN on_hand oh ON oh.item_id = ics.item_id
            WHERE ics.tenant_id = @tenantId
              AND ics.legal_entity_id = @legalEntityId
              AND i.is_active
              AND ics.safety_stock_quantity IS NOT NULL
              AND ics.safety_stock_quantity > 0
              AND COALESCE(oh.quantity, 0) < ics.safety_stock_quantity
            """;
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@asOfExclusive", asOfExclusive),
        };

        if (itemId is { } item)
        {
            sql += Environment.NewLine + "  AND ics.item_id = @itemId";
            parameters.Add(new ReportParameter("@itemId", item));
        }

        sql += Environment.NewLine + "ORDER BY i.code, ics.item_id";

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            parameters,
            reader => new BelowMinimumEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.OptionalIdentifier(3),
                reader.Text(4),
                reader.Number(5),
                reader.Number(6)),
            cancellationToken);
    }

    private sealed record BelowMinimumEntry(
        Guid ItemId,
        string ItemCode,
        string ItemName,
        Guid? ItemCategoryId,
        string Uom,
        decimal SafetyStockQuantity,
        decimal OnHandQuantity);
}
