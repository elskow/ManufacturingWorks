namespace ManufacturingWorks.Contracts;

public readonly record struct Quantity(decimal Value, string Uom)
{
    public static Quantity Zero(string uom) => new(0m, uom);
}
