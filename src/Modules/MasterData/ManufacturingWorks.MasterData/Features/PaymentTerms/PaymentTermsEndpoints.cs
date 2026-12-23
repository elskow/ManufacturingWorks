using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public static class PaymentTermsSupport
{
    public static DateOnly DueDate(string rule, int netDays, DateOnly invoiceDate)
    {
        if (netDays is < 0 or > 365)
        {
            throw new ArgumentOutOfRangeException(nameof(netDays), netDays, "Net days must be between 0 and 365.");
        }

        var shifted = invoiceDate.AddDays(netDays);

        return rule switch
        {
            DueDateRules.InvoiceDate => shifted,
            DueDateRules.EndOfMonth => new DateOnly(
                shifted.Year,
                shifted.Month,
                DateTime.DaysInMonth(shifted.Year, shifted.Month)),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown due-date rule."),
        };
    }
}

internal sealed record PaymentTermsCreateRequest(
    string? Code,
    string? Name,
    string? Description,
    int? NetDays,
    int? DiscountDays,
    decimal? DiscountPercent,
    string? DiscountPercentage,
    string? DueDateRule);

internal sealed record PaymentTermsUpdateRequest(
    string? Name,
    string? Description,
    int? NetDays,
    JsonElement DiscountDays,
    JsonElement DiscountPercent,
    JsonElement DiscountPercentage,
    string? DueDateRule);

internal static class PaymentTermsWrite
{
    internal static int NormalizeNetDays(int? value)
    {
        if (value is not { } netDays || netDays is < 0 or > 365)
        {
            throw InvalidNetDays();
        }

        return netDays;
    }

    internal static (int? DiscountDays, decimal? DiscountPercent) NormalizeDiscount(
        int netDays,
        int? discountDays,
        decimal? discountPercent)
    {
        if (discountDays is null && discountPercent is null)
        {
            return (null, null);
        }

        if (discountDays is not { } days || discountPercent is not { } percent)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "A discount needs both a window and a percentage.",
                new Dictionary<string, string> { ["discount"] = "Set both discountDays and discountPercent, or neither." });
        }

        if (days < 0 || days > netDays)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "The discount window must be between zero and the net days.",
                new Dictionary<string, string> { ["discountDays"] = $"0 to {netDays}." });
        }

        if (percent < 0m || percent > 100m)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "The discount percentage must be between zero and 100.",
                new Dictionary<string, string> { ["discountPercent"] = "0 to 100." });
        }

        var rounded = Math.Round(percent, 4, MidpointRounding.AwayFromZero);

        if (rounded < 0 || rounded > 100)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "The discount percentage must be between zero and 100.",
                new Dictionary<string, string> { ["discountPercent"] = "0 to 100." });
        }

        return (days, rounded);
    }

    internal static decimal? ParseDiscountPercent(decimal? percent, string? text)
    {
        if (text is not { } percentText)
        {
            return percent;
        }

        if (!decimal.TryParse(
                percentText.Trim().TrimEnd('%'),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out var parsed))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "The discount percentage is a decimal number.",
                new Dictionary<string, string> { ["discountPercentage"] = "A decimal number, for example 2.00000000." });
        }

        if (percent is { } explicitPercent && explicitPercent != parsed)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "The two discount percentage fields disagree.",
                new Dictionary<string, string> { ["discountPercentage"] = "Use one percentage value." });
        }

        return parsed;
    }

    internal static string NormalizeDueDateRule(string? value)
    {
        var dueDateRule = value?.Trim().ToLowerInvariant() ?? "";

        if (dueDateRule is not (DueDateRules.InvoiceDate or DueDateRules.EndOfMonth))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "The due-date rule is invoice_date or end_of_month.",
                new Dictionary<string, string> { ["dueDateRule"] = "invoice_date or end_of_month." });
        }

        return dueDateRule;
    }

    internal static PaymentTermsEventPayload Event(Guid eventId, Guid tenantId, PaymentTerm term) => new(
        eventId,
        tenantId,
        term.Id,
        term.Code,
        term.Name,
        term.NetDays,
        term.DueDateRule,
        term.DiscountPercent,
        term.DiscountDays,
        term.IsActive);

    private static Rejection InvalidNetDays() => new(
        RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
        "Net days are between 0 and 365.",
        new Dictionary<string, string> { ["netDays"] = "0 to 365." });

    internal static (bool Present, int? Value) OptionalDiscountDays(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var days))
        {
            return (true, days);
        }

        throw new Rejection(
            RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
            "discountDays must be an integer or null.",
            new Dictionary<string, string> { ["discountDays"] = "Integer or null." });
    }

    internal static (bool Present, decimal? Value) OptionalDiscountPercent(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var percent))
        {
            return (true, percent);
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();

            if (string.IsNullOrWhiteSpace(text))
            {
                return (true, null);
            }

            if (decimal.TryParse(text.Trim().TrimEnd('%'), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            {
                return (true, parsed);
            }
        }

        throw new Rejection(
            RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
            "discountPercent must be a decimal or null.",
            new Dictionary<string, string> { ["discountPercent"] = "Decimal or null." });
    }

    internal static (bool Present, string? Value) OptionalDiscountPercentText(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return (true, value.GetString());
        }

        throw new Rejection(
            RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
            "discountPercentage must be a decimal string or null.",
            new Dictionary<string, string> { ["discountPercentage"] = "Decimal string or null." });
    }

    internal static async Task<bool> IsInUseAsync(
        MasterDataDbContext database,
        Guid tenantId,
        Guid paymentTermId,
        CancellationToken cancellationToken)
    {
        var customer = await (from profile in database.CustomerProfiles.AsNoTracking()
                              join partner in database.BusinessPartners.AsNoTracking() on profile.PartnerId equals partner.Id
                              where profile.TenantId == tenantId
                                  && profile.PaymentTermId == paymentTermId
                                  && profile.IsActive
                                  && partner.TenantId == tenantId
                                  && partner.IsActive
                              select profile.Id).AnyAsync(cancellationToken);

        if (customer)
        {
            return true;
        }

        return await (from profile in database.SupplierProfiles.AsNoTracking()
                      join partner in database.BusinessPartners.AsNoTracking() on profile.PartnerId equals partner.Id
                      where profile.TenantId == tenantId
                          && profile.PaymentTermId == paymentTermId
                          && profile.IsActive
                          && partner.TenantId == tenantId
                          && partner.IsActive
                      select profile.Id).AnyAsync(cancellationToken);
    }
}

internal static class PaymentTermsListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PaymentTermRead);
        var limit = httpContext.Request.Limit();

        var query = database.PaymentTerms
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var items = rows.Select(MasterDataSupport.PaymentTermView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new PaymentTermPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class PaymentTermsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        PaymentTermsCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PaymentTermManage);

        var code = MasterDataSupport.Code(request.Code);
        var name = MasterDataSupport.Name(request.Name ?? request.Description, 200);
        var netDays = PaymentTermsWrite.NormalizeNetDays(request.NetDays);
        var discountPercent = PaymentTermsWrite.ParseDiscountPercent(request.DiscountPercent, request.DiscountPercentage);
        var (discountDays, normalizedPercent) = PaymentTermsWrite.NormalizeDiscount(netDays, request.DiscountDays, discountPercent);
        var dueDateRule = PaymentTermsWrite.NormalizeDueDateRule(request.DueDateRule);

        var term = new PaymentTerm
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            NetDays = netDays,
            DiscountDays = discountDays,
            DiscountPercent = normalizedPercent,
            DueDateRule = dueDateRule,
            IsActive = true,
        };

        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.PaymentTerms.Add(term);
        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "PaymentTermsChanged",
            PaymentTermsWrite.Event(eventId, tenantId, term),
            now,
            httpContext.TraceIdentifier);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_DUPLICATE,
                $"The code {code} already exists in this tenant.",
                new Dictionary<string, string> { ["code"] = code });
        }

        await auditTrail.Append(
            new AuditEntry(
                "payment-terms.create",
                "payment_term",
                term.Id,
                Guid.Empty,
                null,
                MasterDataSupport.PaymentTermView(term)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(term.Version);
        return Results.Created($"/api/v1/payment-terms/{term.Id}", MasterDataSupport.PaymentTermView(term));
    }
}

internal static class PaymentTermsUpdateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid paymentTermId,
        PaymentTermsUpdateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PaymentTermManage);
        var existing = await database.PaymentTerms
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == paymentTermId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The payment term does not exist.");

        var (hasDiscountDays, requestedDiscountDays) = PaymentTermsWrite.OptionalDiscountDays(request.DiscountDays);
        var (hasDiscountPercent, requestedDiscountPercent) = PaymentTermsWrite.OptionalDiscountPercent(request.DiscountPercent);
        var (hasDiscountPercentText, requestedDiscountPercentText) = PaymentTermsWrite.OptionalDiscountPercentText(request.DiscountPercentage);
        var hasDiscountInput = hasDiscountDays || hasDiscountPercent || hasDiscountPercentText;

        if (request.Name is null
            && request.Description is null
            && request.NetDays is null
            && !hasDiscountInput
            && request.DueDateRule is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The update must change at least one field.",
                new Dictionary<string, string> { ["name"] = "Provide a field to update." });
        }

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);
        var name = request.Name is null && request.Description is null
            ? existing.Name
            : MasterDataSupport.Name(request.Name ?? request.Description, 200);
        var netDays = request.NetDays is null
            ? existing.NetDays
            : PaymentTermsWrite.NormalizeNetDays(request.NetDays);
        var inputDays = hasDiscountDays ? requestedDiscountDays : existing.DiscountDays;
        var inputPercent = existing.DiscountPercent;

        if (hasDiscountPercent)
        {
            inputPercent = requestedDiscountPercent;
        }

        if (hasDiscountPercentText)
        {
            inputPercent = string.IsNullOrWhiteSpace(requestedDiscountPercentText)
                ? null
                : PaymentTermsWrite.ParseDiscountPercent(inputPercent, requestedDiscountPercentText);
        }

        var (discountDays, discountPercent) = hasDiscountInput || request.NetDays is not null
            ? PaymentTermsWrite.NormalizeDiscount(netDays, inputDays, inputPercent)
            : (existing.DiscountDays, existing.DiscountPercent);
        var dueDateRule = request.DueDateRule is null
            ? existing.DueDateRule
            : PaymentTermsWrite.NormalizeDueDateRule(request.DueDateRule);

        if (name == existing.Name
            && netDays == existing.NetDays
            && discountDays == existing.DiscountDays
            && discountPercent == existing.DiscountPercent
            && dueDateRule == existing.DueDateRule)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.PaymentTermView(existing));
        }

        var after = existing with
        {
            Name = name,
            NetDays = netDays,
            DiscountDays = discountDays,
            DiscountPercent = discountPercent,
            DueDateRule = dueDateRule,
            Version = existing.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.PaymentTerms
            .Where(x => x.Id == paymentTermId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Name, name)
                    .SetProperty(x => x.NetDays, netDays)
                    .SetProperty(x => x.DiscountDays, discountDays)
                    .SetProperty(x => x.DiscountPercent, discountPercent)
                    .SetProperty(x => x.DueDateRule, dueDateRule)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {existing.Version}.",
                new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
        }

        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "PaymentTermsChanged",
            PaymentTermsWrite.Event(eventId, tenantId, after),
            now,
            httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "payment-terms.update",
                "payment_term",
                paymentTermId,
                Guid.Empty,
                MasterDataSupport.PaymentTermView(existing),
                MasterDataSupport.PaymentTermView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.PaymentTermView(after));
    }
}

internal static class PaymentTermsDeactivateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid paymentTermId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PaymentTermManage);
        var existing = await database.PaymentTerms
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == paymentTermId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The payment term does not exist.");

        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);

        if (!existing.IsActive)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.PaymentTermView(existing));
        }

        if (await PaymentTermsWrite.IsInUseAsync(database, tenantId, existing.Id, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERM_IN_USE,
                "The payment term is referenced by an active customer or supplier profile.",
                new Dictionary<string, string> { ["paymentTermId"] = existing.Id.ToString() });
        }

        var after = existing with
        {
            IsActive = false,
            Version = existing.Version + 1,
        };
        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var updated = await database.PaymentTerms
            .Where(x => x.Id == paymentTermId && x.TenantId == tenantId && x.Version == expectedVersion)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsActive, false)
                    .SetProperty(x => x.Version, after.Version),
                cancellationToken);

        if (updated == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {existing.Version}.",
                new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
        }

        MasterDataSupport.Enqueue(
            database,
            eventId,
            tenantId,
            "PaymentTermsChanged",
            PaymentTermsWrite.Event(eventId, tenantId, after),
            now,
            httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "payment-terms.deactivate",
                "payment_term",
                paymentTermId,
                Guid.Empty,
                MasterDataSupport.PaymentTermView(existing),
                MasterDataSupport.PaymentTermView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.PaymentTermView(after));
    }
}
