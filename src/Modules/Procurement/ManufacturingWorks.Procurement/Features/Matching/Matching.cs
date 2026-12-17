using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Procurement;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Procurement;

internal sealed record MatchLineComputation(
    Guid PurchaseOrderLineId,
    string Uom,
    decimal OrderedQuantity,
    decimal ReceivedQuantity,
    decimal InvoicedQuantity,
    decimal QuantityVariance,
    decimal PriceVariance,
    decimal AmountVariance,
    bool WithinTolerance,
    string? OverrideReason,
    Guid? OverrideActorUserId,
    DateTimeOffset? OverriddenAt)
{
    internal bool Overridden => !string.IsNullOrWhiteSpace(OverrideReason);

    internal bool Passed => WithinTolerance || Overridden;
}

internal static class Matching
{
    internal static IReadOnlyList<MatchLineComputation> Compute(
        IEnumerable<PurchaseOrderLine> lines,
        decimal tolerancePercent)
    {
        var results = new List<MatchLineComputation>();

        foreach (var line in lines.OrderBy(x => x.LineNumber))
        {
            var ordered = Amounts.RoundQuantity(line.OrderedQuantity);
            var received = Amounts.RoundQuantity(line.ReceivedQuantity);
            var invoiced = Amounts.RoundQuantity(line.InvoicedQuantity);
            var quantityVariance = invoiced > 0
                ? Amounts.RoundQuantity(invoiced - received)
                : Amounts.RoundQuantity(received - ordered);
            var priceVariance = invoiced > 0 && line.InvoicedUnitPrice is { } invoicedUnitPrice
                ? Amounts.RoundMoney(invoicedUnitPrice - line.UnitPrice)
                : 0m;
            var amountVariance = Amounts.RoundMoney(quantityVariance * line.UnitPrice + priceVariance * invoiced);
            var quantityTolerance = ordered * tolerancePercent / 100m;
            var priceTolerance = Math.Abs(line.UnitPrice) * tolerancePercent / 100m;
            var withinTolerance = Math.Abs(quantityVariance) <= quantityTolerance
                && Math.Abs(priceVariance) <= priceTolerance;

            results.Add(new MatchLineComputation(
                line.Id,
                line.Uom,
                ordered,
                received,
                invoiced,
                quantityVariance,
                priceVariance,
                amountVariance,
                withinTolerance,
                line.MatchOverrideReason,
                line.MatchOverrideActorUserId,
                line.MatchOverriddenAt));
        }

        return results;
    }

    internal static string Status(IReadOnlyList<MatchLineComputation> lines) =>
        lines.All(x => x.Passed) ? "matched" : "exception";

    internal static string LineStatus(MatchLineComputation line) =>
        line.Passed ? "passed" : "exception";
}
