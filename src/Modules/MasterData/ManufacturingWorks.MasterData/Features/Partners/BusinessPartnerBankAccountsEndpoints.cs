using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal sealed record BusinessPartnerBankAccountCreateRequest(
    string? BankName,
    string? AccountNumber,
    string? AccountHolderName,
    string? Branch,
    string? SwiftCode,
    string? CurrencyCode,
    bool? IsPrimary);

internal sealed record BusinessPartnerBankAccountPatchRequest(
    string? BankName,
    string? AccountNumber,
    string? AccountHolderName,
    JsonElement Branch,
    JsonElement SwiftCode,
    JsonElement CurrencyCode,
    bool? IsPrimary,
    bool? IsActive);

internal static class BusinessPartnerBankAccountWrite
{
    internal static string AccountNumber(string? value)
    {
        var accountNumber = value?.Trim().ToUpperInvariant() ?? "";

        if (accountNumber.Length is 0 or > 64 || accountNumber.Any(char.IsControl))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "An account number is 1 to 64 characters.",
                new Dictionary<string, string> { ["accountNumber"] = "Required, at most 64 characters." });
        }

        return accountNumber;
    }

    internal static string? SwiftCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = value.Trim().ToUpperInvariant();
        var valid = code.Length is 8 or 11
            && code[..6].All(char.IsAsciiLetter)
            && code[6..].All(char.IsAsciiLetterOrDigit);

        if (!valid)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A SWIFT code is 8 or 11 alphanumeric characters with six leading letters.",
                new Dictionary<string, string> { ["swiftCode"] = "8 or 11 characters, e.g. DEUTDEFF or DEUTDEFF500." });
        }

        return code;
    }

    internal static async Task<string?> CurrencyAsync(
        MasterDataDbContext database,
        Guid tenantId,
        string? value,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = value.Trim().ToUpperInvariant();

        if (code.Length != 3 || !code.All(char.IsAsciiLetter))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A currency code is three ISO 4217 letters.",
                new Dictionary<string, string> { ["currencyCode"] = "Three letters, for example IDR." });
        }

        var exists = await database.Currencies
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == code && x.IsActive, cancellationToken);

        if (!exists)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CURRENCY_UNKNOWN,
                "The currency does not exist in the tenant catalog.",
                new Dictionary<string, string> { ["currencyCode"] = "An active tenant currency code." });
        }

        return code;
    }
}

internal static class BusinessPartnerBankAccountsListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);
        await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var limit = httpContext.Request.Limit();

        var query = database.BusinessPartnerBankAccounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.PartnerId == partnerId);

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
        var items = rows.Select(MasterDataSupport.BankAccountView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new BusinessPartnerBankAccountPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}

internal static class BusinessPartnerBankAccountsGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid bankAccountId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);
        await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var account = await RequireAccount(database, tenantId, partnerId, bankAccountId, cancellationToken);

        httpContext.SetVersionHeader(account.Version);
        return Results.Ok(MasterDataSupport.BankAccountView(account));
    }

    internal static async Task<BusinessPartnerBankAccount> RequireAccount(
        MasterDataDbContext database,
        Guid tenantId,
        Guid partnerId,
        Guid bankAccountId,
        CancellationToken cancellationToken) =>
        await database.BusinessPartnerBankAccounts
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == bankAccountId && x.TenantId == tenantId && x.PartnerId == partnerId,
                cancellationToken)
        ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The partner bank account does not exist.");
}

internal static class BusinessPartnerBankAccountsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        BusinessPartnerBankAccountCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        var bankName = MasterDataSupport.Name(request.BankName, 120, "bankName");
        var accountNumber = BusinessPartnerBankAccountWrite.AccountNumber(request.AccountNumber);
        var accountHolderName = MasterDataSupport.Name(request.AccountHolderName, 200, "accountHolderName");
        var branch = MasterDataSupport.OptionalText(request.Branch, 120, "branch");
        var swiftCode = BusinessPartnerBankAccountWrite.SwiftCode(request.SwiftCode);
        var currencyCode = await BusinessPartnerBankAccountWrite.CurrencyAsync(
            database,
            tenantId,
            request.CurrencyCode,
            cancellationToken);
        var isPrimary = request.IsPrimary ?? false;
        var now = DateTimeOffset.UtcNow;

        if (await database.BusinessPartnerBankAccounts
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.PartnerId == partnerId
                    && x.IsActive
                    && x.AccountNumber == accountNumber,
                cancellationToken))
        {
            throw Duplicate(accountNumber);
        }

        var account = new BusinessPartnerBankAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PartnerId = partnerId,
            Version = 1,
            BankName = bankName,
            AccountNumber = accountNumber,
            AccountHolderName = accountHolderName,
            Branch = branch,
            SwiftCode = swiftCode,
            CurrencyCode = currencyCode,
            IsPrimary = isPrimary,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        if (isPrimary)
        {
            await ClearOtherPrimariesAsync(database, tenantId, partnerId, account.Id, now, cancellationToken);
        }

        database.BusinessPartnerBankAccounts.Add(account);
        MasterDataSupport.EnqueuePartnerUpdated(
            database,
            Guid.NewGuid(),
            tenantId,
            partner,
            now,
            null,
            httpContext.TraceIdentifier);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            if (DatabaseErrors.UniqueViolationConstraint(exception) is { } constraint
                && constraint.Contains("active_account", StringComparison.Ordinal))
            {
                throw Duplicate(accountNumber);
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "Another bank account changed at the same time.",
                new Dictionary<string, string> { ["partnerId"] = partnerId.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.bank-account.create",
                "business_partner_bank_account",
                account.Id,
                Guid.Empty,
                null,
                MasterDataSupport.BankAccountView(account)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(account.Version);
        return Results.Created(
            $"/api/v1/business-partners/{partnerId}/bank-accounts/{account.Id}",
            MasterDataSupport.BankAccountView(account));
    }

    internal static Rejection Duplicate(string accountNumber) => new(
        RejectionCodes.MASTERDATA_BANK_ACCOUNT_DUPLICATE,
        "An active bank account with this account number already exists for the partner.",
        new Dictionary<string, string> { ["accountNumber"] = accountNumber });

    internal static Task<int> ClearOtherPrimariesAsync(
        MasterDataDbContext database,
        Guid tenantId,
        Guid partnerId,
        Guid accountId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        database.BusinessPartnerBankAccounts
            .Where(x => x.TenantId == tenantId
                && x.PartnerId == partnerId
                && x.Id != accountId
                && x.IsPrimary)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsPrimary, false)
                    .SetProperty(x => x.Version, x => x.Version + 1)
                    .SetProperty(x => x.UpdatedAt, now),
                cancellationToken);
}

internal static class BusinessPartnerBankAccountsPatchEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid bankAccountId,
        BusinessPartnerBankAccountPatchRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var existing = await BusinessPartnerBankAccountsGetEndpoint.RequireAccount(
            database,
            tenantId,
            partnerId,
            bankAccountId,
            cancellationToken);
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);
        var (hasBranch, requestedBranch) = MasterDataSupport.OptionalString(request.Branch, "branch");
        var (hasSwift, requestedSwift) = MasterDataSupport.OptionalString(request.SwiftCode, "swiftCode");
        var (hasCurrency, requestedCurrency) = MasterDataSupport.OptionalString(request.CurrencyCode, "currencyCode");

        if (request.BankName is null
            && request.AccountNumber is null
            && request.AccountHolderName is null
            && !hasBranch
            && !hasSwift
            && !hasCurrency
            && request.IsPrimary is null
            && request.IsActive is null)
        {
            throw new Rejection(RejectionCodes.MASTERDATA_VALUE_INVALID, "A bank account update carries at least one field.");
        }

        var bankName = request.BankName is null ? existing.BankName : MasterDataSupport.Name(request.BankName, 120, "bankName");
        var accountNumber = request.AccountNumber is null
            ? existing.AccountNumber
            : BusinessPartnerBankAccountWrite.AccountNumber(request.AccountNumber);
        var accountHolderName = request.AccountHolderName is null
            ? existing.AccountHolderName
            : MasterDataSupport.Name(request.AccountHolderName, 200, "accountHolderName");
        var branch = hasBranch ? MasterDataSupport.OptionalText(requestedBranch, 120, "branch") : existing.Branch;
        var swiftCode = hasSwift ? BusinessPartnerBankAccountWrite.SwiftCode(requestedSwift) : existing.SwiftCode;
        var currencyCode = hasCurrency
            ? await BusinessPartnerBankAccountWrite.CurrencyAsync(database, tenantId, requestedCurrency, cancellationToken)
            : existing.CurrencyCode;
        var isActive = request.IsActive ?? existing.IsActive;
        var isPrimary = request.IsPrimary ?? existing.IsPrimary;

        if (!isActive)
        {
            if (request.IsPrimary == true)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_VALUE_INVALID,
                    "An inactive bank account cannot be primary.",
                    new Dictionary<string, string> { ["isPrimary"] = "Only an active account can be primary." });
            }

            isPrimary = false;
        }

        if (isActive
            && await database.BusinessPartnerBankAccounts
                .AsNoTracking()
                .AnyAsync(
                    x => x.TenantId == tenantId
                        && x.PartnerId == partnerId
                        && x.IsActive
                        && x.AccountNumber == accountNumber
                        && x.Id != bankAccountId,
                    cancellationToken))
        {
            throw BusinessPartnerBankAccountsCreateEndpoint.Duplicate(accountNumber);
        }

        var changed = bankName != existing.BankName
            || accountNumber != existing.AccountNumber
            || accountHolderName != existing.AccountHolderName
            || branch != existing.Branch
            || swiftCode != existing.SwiftCode
            || currencyCode != existing.CurrencyCode
            || isPrimary != existing.IsPrimary
            || isActive != existing.IsActive;

        if (!changed)
        {
            httpContext.SetVersionHeader(existing.Version);
            return Results.Ok(MasterDataSupport.BankAccountView(existing));
        }

        var now = DateTimeOffset.UtcNow;
        var after = existing with
        {
            BankName = bankName,
            AccountNumber = accountNumber,
            AccountHolderName = accountHolderName,
            Branch = branch,
            SwiftCode = swiftCode,
            CurrencyCode = currencyCode,
            IsPrimary = isPrimary,
            IsActive = isActive,
            Version = existing.Version + 1,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            if (isPrimary && request.IsPrimary == true)
            {
                await BusinessPartnerBankAccountsCreateEndpoint.ClearOtherPrimariesAsync(
                    database,
                    tenantId,
                    partnerId,
                    bankAccountId,
                    now,
                    cancellationToken);
            }

            var updated = await database.BusinessPartnerBankAccounts
                .Where(x => x.Id == bankAccountId
                    && x.TenantId == tenantId
                    && x.PartnerId == partnerId
                    && x.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.BankName, after.BankName)
                        .SetProperty(x => x.AccountNumber, after.AccountNumber)
                        .SetProperty(x => x.AccountHolderName, after.AccountHolderName)
                        .SetProperty(x => x.Branch, after.Branch)
                        .SetProperty(x => x.SwiftCode, after.SwiftCode)
                        .SetProperty(x => x.CurrencyCode, after.CurrencyCode)
                        .SetProperty(x => x.IsPrimary, after.IsPrimary)
                        .SetProperty(x => x.IsActive, after.IsActive)
                        .SetProperty(x => x.Version, after.Version)
                        .SetProperty(x => x.UpdatedAt, after.UpdatedAt),
                    cancellationToken);

            if (updated == 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                    $"The record is at version {existing.Version}.",
                    new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
            }
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            if (DatabaseErrors.UniqueViolationConstraint(exception) is { } constraint
                && constraint.Contains("active_account", StringComparison.Ordinal))
            {
                throw BusinessPartnerBankAccountsCreateEndpoint.Duplicate(accountNumber);
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "Another bank account changed at the same time.",
                new Dictionary<string, string> { ["partnerId"] = partnerId.ToString() });
        }

        MasterDataSupport.EnqueuePartnerUpdated(
            database,
            Guid.NewGuid(),
            tenantId,
            partner,
            now,
            null,
            httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.bank-account.update",
                "business_partner_bank_account",
                bankAccountId,
                Guid.Empty,
                MasterDataSupport.BankAccountView(existing),
                MasterDataSupport.BankAccountView(after)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(after.Version);
        return Results.Ok(MasterDataSupport.BankAccountView(after));
    }
}

internal static class BusinessPartnerBankAccountsDeleteEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid bankAccountId,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerManage);
        var partner = await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);
        var existing = await BusinessPartnerBankAccountsGetEndpoint.RequireAccount(
            database,
            tenantId,
            partnerId,
            bankAccountId,
            cancellationToken);
        var expectedVersion = MasterDataSupport.RequiredVersion(httpContext.Request, existing.Version);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var deleted = await database.BusinessPartnerBankAccounts
            .Where(x => x.Id == bankAccountId
                && x.TenantId == tenantId
                && x.PartnerId == partnerId
                && x.Version == expectedVersion)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {existing.Version}.",
                new Dictionary<string, string> { ["version"] = existing.Version.ToString() });
        }

        MasterDataSupport.EnqueuePartnerUpdated(
            database,
            Guid.NewGuid(),
            tenantId,
            partner,
            now,
            null,
            httpContext.TraceIdentifier);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "business-partner.bank-account.delete",
                "business_partner_bank_account",
                bankAccountId,
                Guid.Empty,
                MasterDataSupport.BankAccountView(existing),
                null),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }
}
