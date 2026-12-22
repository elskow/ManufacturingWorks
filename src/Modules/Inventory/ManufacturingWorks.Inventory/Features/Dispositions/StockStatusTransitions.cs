using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Inventory;

internal static class StockStatusTransitions
{
    internal static readonly string[] KnownStatuses =
    [
        StockStatuses.Available,
        StockStatuses.QualityHold,
        StockStatuses.Blocked,
        StockStatuses.InTransit,
        StockStatuses.Scrap,
    ];

    internal static string EnsureKnown(string? status)
    {
        var normalized = (status ?? "").Trim().ToLowerInvariant();

        if (!KnownStatuses.Contains(normalized, StringComparer.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_STATUS_INVALID,
                "The stock status is not one of the inventory statuses.",
                new Dictionary<string, string> { ["stockStatus"] = normalized });
        }

        return normalized;
    }

    internal static bool IsAllowed(string from, string to) => (from, to) switch
    {
        (StockStatuses.Available, StockStatuses.QualityHold) => true,
        (StockStatuses.Available, StockStatuses.Blocked) => true,
        (StockStatuses.Available, StockStatuses.Scrap) => true,
        (StockStatuses.QualityHold, StockStatuses.Available) => true,
        (StockStatuses.QualityHold, StockStatuses.Blocked) => true,
        (StockStatuses.QualityHold, StockStatuses.Scrap) => true,
        (StockStatuses.Blocked, StockStatuses.Available) => true,
        (StockStatuses.Blocked, StockStatuses.QualityHold) => true,
        (StockStatuses.Blocked, StockStatuses.Scrap) => true,
        (StockStatuses.InTransit, StockStatuses.Available) => true,
        _ => false,
    };

    internal static bool RequiresVerifiedReference(string fromStatus, string targetStatus) =>
        string.Equals(fromStatus, StockStatuses.QualityHold, StringComparison.Ordinal)
        || (string.Equals(fromStatus, StockStatuses.Blocked, StringComparison.Ordinal)
            && string.Equals(targetStatus, StockStatuses.Available, StringComparison.Ordinal));

    internal static string? ExpectedCurrentStatus(string targetStatus) => targetStatus switch
    {
        StockStatuses.Available => null,
        StockStatuses.QualityHold => StockStatuses.Available,
        _ => StockStatuses.QualityHold,
    };

    internal static void EnsureAllowed(string from, string to)
    {
        if (!IsAllowed(from, to))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STATUS_TRANSITION_INVALID,
                $"The transition from {from} to {to} is not permitted.",
                new Dictionary<string, string> { ["from"] = from, ["to"] = to });
        }
    }
}
