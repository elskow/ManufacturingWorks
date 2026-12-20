namespace ManufacturingWorks.SharedKernel;

public static class Amounts
{
    public static decimal RoundMoney(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);

    public static decimal RoundQuantity(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

    public static decimal RoundRate(decimal value) =>
        Math.Round(value, 8, MidpointRounding.AwayFromZero);

    public static decimal ConvertCurrency(decimal amount, decimal rate) =>
        RoundMoney(amount * rate);

    public static decimal RoundPercent(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);
}
