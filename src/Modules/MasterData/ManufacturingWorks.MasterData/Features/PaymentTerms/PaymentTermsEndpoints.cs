using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace ManufacturingWorks.MasterData;

public static class PaymentTermsSupport
{
    public static DateOnly DueDate(string rule, int netDays, DateOnly invoiceDate)
    {
        if (netDays is < 1 or > 365)
        {
            throw new ArgumentOutOfRangeException(nameof(netDays), netDays, "Net days must be between 1 and 365.");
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

internal static class PaymentTermsListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PaymentTermManage);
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
        var netDays = request.NetDays ?? 0;

        if (netDays is < 1 or > 365)
        {
            throw InvalidNetDays();
        }

        var percent = DiscountPercent(request);

        if ((request.DiscountDays is null) != (percent is null))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "A discount needs both a window and a percentage.",
                new Dictionary<string, string> { ["discount"] = "Set both discountDays and discountPercent, or neither." });
        }

        int? discountDays = null;
        decimal? discountPercent = null;

        if (request.DiscountDays is { } days && percent is { } percentValue)
        {
            if (days < 1 || days >= netDays)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                    "The discount window is at least one day and shorter than the net days.",
                    new Dictionary<string, string> { ["discountDays"] = $"1 to {netDays - 1}." });
            }

            var rounded = Math.Round(percentValue, 4, MidpointRounding.AwayFromZero);

            if (rounded <= 0 || rounded >= 100)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                    "The discount percentage is greater than zero and below 100.",
                    new Dictionary<string, string> { ["discountPercent"] = "Greater than 0 and below 100." });
            }

            discountDays = days;
            discountPercent = rounded;
        }

        var dueDateRule = request.DueDateRule?.Trim().ToLowerInvariant() ?? "";

        if (dueDateRule is not (DueDateRules.InvoiceDate or DueDateRules.EndOfMonth))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
                "The due-date rule is invoice_date or end_of_month.",
                new Dictionary<string, string> { ["dueDateRule"] = "invoice_date or end_of_month." });
        }

        var term = new PaymentTerm
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            NetDays = netDays,
            DiscountDays = discountDays,
            DiscountPercent = discountPercent,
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
            new PaymentTermsEventPayload(
                eventId,
                tenantId,
                term.Id,
                term.Code,
                term.Name,
                term.NetDays,
                term.DueDateRule,
                term.DiscountPercent,
                term.DiscountDays,
                term.IsActive),
            now);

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

    private static decimal? DiscountPercent(PaymentTermsCreateRequest request)
    {
        var percent = request.DiscountPercent;

        if (request.DiscountPercentage is not { } text)
        {
            return percent;
        }

        if (!decimal.TryParse(
                text.Trim().TrimEnd('%'),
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

    private static Rejection InvalidNetDays() => new(
        RejectionCodes.MASTERDATA_PAYMENT_TERMS_INVALID,
        "Net days are between 1 and 365.",
        new Dictionary<string, string> { ["netDays"] = "1 to 365." });
}
