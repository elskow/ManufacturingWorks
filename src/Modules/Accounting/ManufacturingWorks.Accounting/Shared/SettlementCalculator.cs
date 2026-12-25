namespace ManufacturingWorks.Accounting;

internal sealed record FxSettlement(
    decimal SettlementBase,
    decimal AllocatedBase,
    decimal CarryingTotal,
    decimal ControlAmount,
    decimal FxDifference);

internal static class SettlementCalculator
{
    internal static FxSettlement ComputeFx(
        decimal settlementAmount,
        decimal allocatedAmount,
        IReadOnlyList<(decimal Amount, decimal InvoiceRate)> allocations,
        decimal fxRate,
        bool isReceivable)
    {
        var carryingTotal = Amounts.RoundMoney(
            allocations.Sum(x => Amounts.ConvertCurrency(x.Amount, x.InvoiceRate)));
        var allocatedBase = Amounts.ConvertCurrency(allocatedAmount, fxRate);
        var settlementBase = Amounts.ConvertCurrency(settlementAmount, fxRate);
        var controlAmount = Amounts.RoundMoney(carryingTotal + (settlementBase - allocatedBase));
        var fxDifference = Amounts.RoundMoney(
            isReceivable ? allocatedBase - carryingTotal : carryingTotal - allocatedBase);

        return new FxSettlement(
            settlementBase,
            allocatedBase,
            carryingTotal,
            controlAmount,
            fxDifference);
    }

    internal static JournalLineInput FxDifferenceLine(
        Account fxAccount,
        decimal fxDifference,
        string documentNumber) =>
        fxDifference > 0m
            ? Subledger.Credit(fxAccount, fxDifference, $"{documentNumber} FX gain on settlement")
            : Subledger.Debit(fxAccount, -fxDifference, $"{documentNumber} FX loss on settlement");
}
