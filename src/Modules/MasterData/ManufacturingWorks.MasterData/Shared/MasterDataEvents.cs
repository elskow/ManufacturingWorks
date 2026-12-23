using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal sealed record ItemSnapshotPayload(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    string ItemType,
    string BaseUom,
    TrackingPayload Tracking,
    int? ShelfLifeDays,
    bool Active);

internal sealed record ItemEventPayload(
    Guid EventId,
    Guid TenantId,
    Guid Id,
    string Code,
    string Name,
    string? Description,
    string ItemType,
    string BaseUom,
    TrackingPayload Tracking,
    int? ShelfLifeDays,
    bool Active,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ItemSnapshotPayload? Before);

internal sealed record UomConversionEventPayload(
    Guid EventId,
    Guid TenantId,
    Guid Id,
    Guid ItemId,
    string ItemCode,
    string BaseUom,
    string AlternateUom,
    decimal Factor,
    bool Deleted);

internal sealed record BusinessPartnerSnapshotPayload(
    Guid Id,
    string Code,
    string Name,
    string CountryCode,
    bool IsCustomer,
    bool IsSupplier,
    bool IsActive);

internal sealed record BusinessPartnerEventPayload(
    Guid EventId,
    Guid TenantId,
    Guid PartnerId,
    string Code,
    string Name,
    string CountryCode,
    bool IsCustomer,
    bool IsSupplier,
    bool IsActive,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BusinessPartnerSnapshotPayload? Before);

internal sealed record PaymentTermsEventPayload(
    Guid EventId,
    Guid TenantId,
    Guid Id,
    string Code,
    string Name,
    int NetDays,
    string DueDateRule,
    decimal? DiscountPercent,
    int? DiscountDays,
    bool IsActive);

