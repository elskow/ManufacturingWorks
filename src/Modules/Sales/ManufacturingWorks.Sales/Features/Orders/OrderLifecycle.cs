using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static class OrderLifecycle
{
    private static readonly IReadOnlyDictionary<string, string[]> Transitions =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [SalesOrderStatuses.Draft] = [SalesOrderStatuses.Confirmed, SalesOrderStatuses.Cancelled],
            [SalesOrderStatuses.Confirmed] =
            [
                SalesOrderStatuses.PartiallyReserved,
                SalesOrderStatuses.Reserved,
                SalesOrderStatuses.Rejected,
                SalesOrderStatuses.Cancelled,
            ],
            [SalesOrderStatuses.PartiallyReserved] =
            [
                SalesOrderStatuses.Reserved,
                SalesOrderStatuses.PartiallyDelivered,
                SalesOrderStatuses.Cancelled,
            ],
            [SalesOrderStatuses.Reserved] =
            [
                SalesOrderStatuses.PartiallyDelivered,
                SalesOrderStatuses.Delivered,
                SalesOrderStatuses.Cancelled,
            ],
            [SalesOrderStatuses.PartiallyDelivered] =
            [
                SalesOrderStatuses.Delivered,
            ],
            [SalesOrderStatuses.Delivered] =
            [
                SalesOrderStatuses.PartiallyInvoiced,
                SalesOrderStatuses.Invoiced,
            ],
            [SalesOrderStatuses.PartiallyInvoiced] = [SalesOrderStatuses.Invoiced],
            [SalesOrderStatuses.Invoiced] = [SalesOrderStatuses.Completed],
            [SalesOrderStatuses.Completed] = [],
            [SalesOrderStatuses.Rejected] = [],
            [SalesOrderStatuses.Cancelled] = [],
        };

    internal static void EnsureTransition(string from, string to)
    {
        if (Transitions.TryGetValue(from, out var allowed) && allowed.Contains(to, StringComparer.Ordinal))
        {
            return;
        }

        throw new Rejection(
            RejectionCodes.SALES_ORDER_TRANSITION_INVALID,
            $"A sales order cannot move from {from} to {to}.",
            new Dictionary<string, string> { ["status"] = from, ["targetStatus"] = to });
    }

    internal static string AfterReserve(IEnumerable<SalesOrderLine> lines, string current)
    {
        var rows = lines.ToList();
        var allCovered = rows.All(x => x.ReservedQuantity + x.DeliveredQuantity + x.CancelledQuantity >= x.OrderedQuantity);
        var anyReserved = rows.Any(x => x.ReservedQuantity > 0);

        if (current == SalesOrderStatuses.Cancelled || current == SalesOrderStatuses.Rejected)
        {
            return current;
        }

        if (allCovered && current is SalesOrderStatuses.Confirmed or SalesOrderStatuses.PartiallyReserved or SalesOrderStatuses.Reserved)
        {
            return SalesOrderStatuses.Reserved;
        }

        if (anyReserved && current is SalesOrderStatuses.Confirmed or SalesOrderStatuses.PartiallyReserved)
        {
            return SalesOrderStatuses.PartiallyReserved;
        }

        return current;
    }

    internal static string AfterDelivery(
        IEnumerable<SalesOrderLine> lines,
        string current,
        bool allInvoiced)
    {
        var rows = lines.ToList();
        var anyDelivered = rows.Any(x => x.DeliveredQuantity > 0);
        var allDelivered = rows.All(x => x.DeliveredQuantity + x.CancelledQuantity >= x.OrderedQuantity);

        if (!anyDelivered)
        {
            return current;
        }

        if (!allDelivered)
        {
            return current is SalesOrderStatuses.Reserved or SalesOrderStatuses.PartiallyReserved
                ? SalesOrderStatuses.PartiallyDelivered
                : current;
        }

        var delivered = SalesOrderStatuses.Delivered;

        return allInvoiced ? SalesOrderStatuses.Invoiced : delivered;
    }
}
