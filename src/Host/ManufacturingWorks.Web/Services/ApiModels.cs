using System.Globalization;
using System.Text.Json.Serialization;

namespace ManufacturingWorks.Web.Services;

public sealed class ApiProblem
{
    public ApiProblem(string code, string detail, int status, IReadOnlyDictionary<string, string> fields)
    {
        Code = code;
        Detail = detail;
        Status = status;
        Fields = fields;
    }

    public string Code { get; }

    public string Detail { get; }

    public int Status { get; }

    public IReadOnlyDictionary<string, string> Fields { get; }

    public string Message => string.IsNullOrWhiteSpace(Detail) ? Code : Detail;
}

public sealed record ApiResponse(bool Ok, int Status, ApiProblem? Problem);

public sealed record ApiResponse<T>(bool Ok, int Status, T? Value, ApiProblem? Problem);

public sealed record PageMeta(string? NextCursor, bool HasMore);

public sealed record Page<T>(
    IReadOnlyList<T> Items,
    [property: System.Text.Json.Serialization.JsonPropertyName("page")] PageMeta Meta);

public sealed record SessionTokens(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt);

public sealed record SessionResponse(
    Guid Id,
    Guid UserId,
    string Scope,
    Guid? TenantId,
    Guid? MembershipId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset IdleExpiresAt,
    SessionTokens Tokens);

public sealed record Tenant(Guid Id, int Version, string LegalName, string CountryCode, string TimeZone, string BaseCurrency, string Status, DateTimeOffset ProvisionedAt);

public sealed record Organization(Guid Id, int Version, string Code, string Name, string Status);

public sealed record LegalEntity(Guid Id, int Version, Guid OrganizationId, string Code, string Name, string CountryCode, string TimeZone, string BaseCurrency, string Status);

public sealed record Address(string Line1, string? Line2, string City, string? PostalCode, string CountryCode);

public sealed record Facility(Guid Id, int Version, Guid LegalEntityId, string Code, string Name, Address? Address, string Status);

public sealed record Warehouse(Guid Id, int Version, Guid LegalEntityId, Guid? FacilityId, string Code, string Name, Guid? DefaultStorageLocationId, string Status);

public sealed record StorageLocation(Guid Id, int Version, Guid WarehouseId, string Code, string Name, bool IsDefault, string Status);

public sealed record Item(
    Guid Id,
    int Version,
    string Code,
    string Name,
    string? Description,
    string ItemType,
    string BaseUom,
    Guid? CategoryId,
    string TrackingPolicy,
    bool ExpiryRequired,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ItemCompanySettings(Guid ItemId, Guid LegalEntityId, bool Purchasable, bool Sellable, bool StockManaged, string? DefaultTaxCode, int Version);

public sealed record ItemRead(Item Item, ItemCompanySettings? Settings);

public sealed record Uom(Guid Id, int Version, string Code, string Name, bool IsActive);

public sealed record UomConversion(Guid Id, Guid ItemId, string FromUom, string ToUom, string Factor, int Version);

public sealed record ItemCategory(Guid Id, int Version, string Code, string Name, Guid? ParentCategoryId, bool IsActive);

public sealed record QuantityValue(string Value, string Uom)
{
    public decimal Amount => decimal.Parse(Value, CultureInfo.InvariantCulture);
}

public sealed record MoneyValue(string Amount, string Currency)
{
    public decimal AmountValue => decimal.Parse(Amount, CultureInfo.InvariantCulture);
}

public sealed record DocumentRef(string Module, string DocumentType, Guid DocumentId, string? DocumentNumber, int? Version);

public sealed record StockAvailabilityRow(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue OnHand,
    QuantityValue Reserved,
    QuantityValue QualityHeld,
    QuantityValue Blocked,
    QuantityValue InTransit,
    QuantityValue Available);

public sealed record StockBalanceRow(
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue Quantity,
    MoneyValue UnitCost,
    MoneyValue Value);

public sealed record StockLedgerEntry(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue Quantity,
    MoneyValue UnitCost,
    MoneyValue Value,
    DocumentRef Source,
    DateTimeOffset OccurredAt,
    Guid ActorUserId,
    Guid EventId,
    Guid? ReversalOf);

public sealed record StockTransfer(
    Guid Id,
    string Reference,
    Guid LegalEntityId,
    Guid ItemId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue Quantity,
    string StockStatus,
    Guid FromWarehouseId,
    Guid FromStorageLocationId,
    Guid ToWarehouseId,
    Guid ToStorageLocationId,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ReceivedAt,
    Guid IssueMovementId,
    Guid? ReceiptMovementId,
    int Version);

public sealed record StockAdjustment(
    Guid Id,
    string Number,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    QuantityValue QuantityDelta,
    MoneyValue ValueDelta,
    string ReasonCode,
    Guid? EvidenceAttachmentId,
    Guid? ApprovalInstanceId,
    Guid? ReversalOf,
    DateTimeOffset? PostedAt,
    Guid ActorUserId,
    Guid MovementId);

public sealed record Reservation(
    Guid Id,
    Guid LegalEntityId,
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    QuantityValue Quantity,
    QuantityValue ReleasedQuantity,
    string Status,
    DocumentRef DemandRef,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    int Version);

public sealed record AuditRecord(
    Guid Id,
    Guid? TenantId,
    Guid? LegalEntityId,
    Guid? ActorUserId,
    string ScopeType,
    Guid? ScopeId,
    string EntityType,
    Guid EntityId,
    string Action,
    System.Text.Json.JsonElement? Before,
    System.Text.Json.JsonElement? After,
    string CorrelationId,
    DateTimeOffset OccurredAt);

public static class ApiJson
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
