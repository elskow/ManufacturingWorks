using System.Text;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    private static string? NormalizeStockStatusFilter(string? stockStatus) =>
        ReportScope.StockStatusFilter(stockStatus);

    private static void AppendActiveLedgerFilter(StringBuilder sql)
    {
        sql.AppendLine("                  AND e.reversal_of_entry_id IS NULL");
        sql.AppendLine("                  AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)");
    }

    private static void AppendOwnershipFilter(
        StringBuilder sql,
        List<ReportParameter> parameters,
        string? ownership,
        Guid? ownerPartyId)
    {
        if (ownership is { } ownershipValue)
        {
            sql.AppendLine("                  AND e.ownership = @ownership");
            if (!parameters.Any(parameter => parameter.Name == "@ownership"))
            {
                parameters.Add(new ReportParameter("@ownership", ownershipValue));
            }
        }

        if (ownerPartyId is { } owner)
        {
            sql.AppendLine("                  AND e.owner_party_id = @ownerPartyId");
            if (!parameters.Any(parameter => parameter.Name == "@ownerPartyId"))
            {
                parameters.Add(new ReportParameter("@ownerPartyId", owner));
            }
        }
    }

    private static string AggregateUom(IEnumerable<string> uoms)
    {
        var distinct = uoms
            .Where(uom => !string.IsNullOrWhiteSpace(uom))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return distinct.Count == 1 ? distinct[0] : "mixed";
    }
}
