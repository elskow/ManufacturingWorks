namespace ManufacturingWorks.SharedKernel;

public sealed class Rejection : Exception
{
    public Rejection(string code, string detail, IReadOnlyDictionary<string, string>? fields = null)
        : base(detail)
    {
        Code = code;
        Fields = fields;
    }

    public Rejection(string code, string detail, string field, string value)
        : this(code, detail, new Dictionary<string, string> { [field] = value })
    {
    }

    public string Code { get; }

    public IReadOnlyDictionary<string, string>? Fields { get; }
}
