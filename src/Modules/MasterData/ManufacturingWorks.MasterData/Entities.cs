namespace ManufacturingWorks.MasterData;

public sealed record Item
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public string ItemType { get; init; } = "";
    public string BaseUomCode { get; init; } = "";
    public Guid? CategoryId { get; init; }
    public bool LotTracked { get; init; }
    public bool SerialTracked { get; init; }
    public bool ExpiryRequired { get; init; }
    public bool IsActive { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record ItemCategory
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public Guid? ParentId { get; init; }
    public bool IsActive { get; init; }
}

public sealed record Uom
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public int Version { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed record ItemUomConversion
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ItemId { get; init; }
    public string UomCode { get; init; } = "";
    public decimal Factor { get; init; }
    public int Version { get; init; }
}

public sealed record ItemCompanySetting
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public Guid ItemId { get; init; }
    public Guid LegalEntityId { get; init; }
    public bool Purchasable { get; init; }
    public bool Sellable { get; init; }
    public bool StockManaged { get; init; }
    public string? DefaultTaxCode { get; init; }
    public int Version { get; init; }
}

public sealed record Currency
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Code { get; init; } = "";
    public int MinorUnits { get; init; }
    public bool IsActive { get; init; }
}

public sealed record OutboxMessage
{
    public Guid Id { get; init; }
    public Guid TenantId { get; init; }
    public string Type { get; init; } = "";
    public string Payload { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset? DispatchedAt { get; init; }
}
