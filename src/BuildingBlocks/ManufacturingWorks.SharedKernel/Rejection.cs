namespace ManufacturingWorks.SharedKernel;

public sealed class Rejection : Exception
{
    public Rejection(string code, string detail, IReadOnlyDictionary<string, string>? fields = null)
        : base(detail)
    {
        Code = code;
        Fields = fields;
    }

    public string Code { get; }

    public IReadOnlyDictionary<string, string>? Fields { get; }
}
