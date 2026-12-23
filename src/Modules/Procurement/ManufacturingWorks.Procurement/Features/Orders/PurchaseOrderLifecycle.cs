using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Procurement;

internal static class PurchaseOrderLifecycle
{
    private static readonly IReadOnlyDictionary<string, string[]> Transitions =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [PurchaseOrderStatuses.Draft] = [PurchaseOrderStatuses.Submitted, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.Submitted] =
                [PurchaseOrderStatuses.Draft, PurchaseOrderStatuses.PendingApproval, PurchaseOrderStatuses.Approved, PurchaseOrderStatuses.Rejected, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.PendingApproval] =
                [PurchaseOrderStatuses.Draft, PurchaseOrderStatuses.Approved, PurchaseOrderStatuses.Rejected, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.Approved] = [PurchaseOrderStatuses.Issued, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.Issued] =
                [PurchaseOrderStatuses.PartiallyReceived, PurchaseOrderStatuses.FullyReceived, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.PartiallyReceived] =
                [PurchaseOrderStatuses.FullyReceived, PurchaseOrderStatuses.Closed, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.FullyReceived] = [PurchaseOrderStatuses.Closed],
            [PurchaseOrderStatuses.Rejected] = [PurchaseOrderStatuses.Draft, PurchaseOrderStatuses.Cancelled],
            [PurchaseOrderStatuses.Cancelled] = [],
            [PurchaseOrderStatuses.Closed] = [],
        };

    internal static void EnsureTransition(string from, string to)
    {
        if (Transitions.TryGetValue(from, out var allowed) && allowed.Contains(to, StringComparer.Ordinal))
        {
            return;
        }

        throw new Rejection(
            RejectionCodes.PROCUREMENT_PO_TRANSITION_INVALID,
            $"A purchase order cannot move from {from} to {to}.",
            new Dictionary<string, string> { ["status"] = from, ["targetStatus"] = to });
    }

    internal static bool RequiresReapproval(decimal previous, decimal updated) => updated > previous;
}
