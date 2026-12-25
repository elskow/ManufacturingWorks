using System.Globalization;
using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class Depreciation
{
    internal static int MonthsElapsed(DateOnly placedInService, DateOnly through)
    {
        if (through < placedInService)
        {
            return 0;
        }

        return (through.Year - placedInService.Year) * 12 + (through.Month - placedInService.Month) + 1;
    }

    internal static decimal Accumulated(
        decimal costAmount,
        decimal salvageAmount,
        int usefulLifeMonths,
        DateOnly placedInService,
        DateOnly through)
    {
        var depreciable = Amounts.RoundMoney(costAmount - salvageAmount);

        if (depreciable <= 0 || usefulLifeMonths <= 0)
        {
            return 0m;
        }

        var months = Math.Clamp(MonthsElapsed(placedInService, through), 0, usefulLifeMonths);

        if (months >= usefulLifeMonths)
        {
            return depreciable;
        }

        return Math.Min(depreciable, Amounts.RoundMoney(depreciable * months / usefulLifeMonths));
    }

    internal static decimal ChargeThrough(FixedAsset asset, DateOnly through)
    {
        var target = Accumulated(asset.CostAmount, asset.SalvageAmount, asset.UsefulLifeMonths, asset.PlacedInServiceDate, through);
        return Amounts.RoundMoney(Math.Max(0m, target - asset.AccumulatedDepreciation));
    }
}

internal static class FixedAssetStatuses
{
    internal const string Active = "active";
    internal const string Retired = "retired";
    internal const string Disposed = "disposed";
}

internal sealed record FixedAssetCreateRequest(
    Guid LegalEntityId,
    string? Code,
    string? Name,
    string? Category,
    DateOnly AcquisitionDate,
    DateOnly PlacedInServiceDate,
    MoneyPayload? CostAmount,
    MoneyPayload? SalvageAmount,
    int UsefulLifeMonths,
    Guid AssetAccountId,
    Guid AccumulatedDepreciationAccountId,
    Guid DepreciationExpenseAccountId,
    string? LocationNote);

internal sealed record FixedAssetDepreciationRunRequest(Guid LegalEntityId, DateOnly AsOfDate);

internal sealed record FixedAssetDisposeRequest(
    DateOnly Date,
    MoneyPayload? ProceedsAmount,
    Guid ProceedsAccountId);

internal sealed record FixedAssetRetireRequest(string? Reason);

internal static class FixedAssetsEndpoints
{
    internal static async Task<IResult> Create(
        FixedAssetCreateRequest request, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities, IAuditTrail auditTrail, ClaimsPrincipal principal,
        HttpContext http, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A fixed asset requires a legal entity, code, name, dates, amounts, life, and accounts.");
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, request.LegalEntityId, cancellationToken);
        var entity = await Subledger.RequireActiveEntityForTenantAsync(legalEntities, tenantId, request.LegalEntityId, cancellationToken);

        var code = Subledger.RequiredText(request.Code, "code", 32).ToUpperInvariant();
        var name = Subledger.RequiredText(request.Name, "name", 128);
        var category = string.IsNullOrWhiteSpace(request.Category) ? null : Subledger.RequiredText(request.Category, "category", 64);
        var locationNote = string.IsNullOrWhiteSpace(request.LocationNote) ? null : Subledger.RequiredText(request.LocationNote, "locationNote", 256);

        if (request.PlacedInServiceDate < request.AcquisitionDate)
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The placed-in-service date may not precede the acquisition date.", "placedInServiceDate", "On or after acquisitionDate.");

        var costAmount = ParseAmount(request.CostAmount, "costAmount", entity.BaseCurrency);
        var salvageAmount = ParseAmount(request.SalvageAmount, "salvageAmount", entity.BaseCurrency);

        if (costAmount <= 0 || salvageAmount < 0 || salvageAmount > costAmount)
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "Cost must be positive and salvage between zero and cost.", "costAmount", "Positive; salvageAmount no more than cost.");

        if (request.UsefulLifeMonths < 1)
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "Useful life must be at least one month.", "usefulLifeMonths", "At least 1.");

        var accountIds = new[] { request.AssetAccountId, request.AccumulatedDepreciationAccountId, request.DepreciationExpenseAccountId };

        if (accountIds.Distinct().Count() != 3 || accountIds.Any(x => x == Guid.Empty))
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The asset, accumulated depreciation, and depreciation expense accounts must be three different accounts.", "assetAccountId", "Three distinct accounts.");

        await AccountsAsync(database, tenantId, request.LegalEntityId, accountIds, cancellationToken);

        var duplicate = await database.FixedAssets
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.LegalEntityId == request.LegalEntityId && x.Code == code, cancellationToken);

        if (duplicate)
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, $"Fixed asset code {code} already exists for the legal entity.", "code", code);

        var asset = new FixedAsset
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            Version = 1,
            Code = code,
            Name = name,
            Category = category,
            AcquisitionDate = request.AcquisitionDate,
            PlacedInServiceDate = request.PlacedInServiceDate,
            CostAmount = costAmount,
            SalvageAmount = salvageAmount,
            UsefulLifeMonths = request.UsefulLifeMonths,
            AssetAccountId = request.AssetAccountId,
            AccumulatedDepreciationAccountId = request.AccumulatedDepreciationAccountId,
            DepreciationExpenseAccountId = request.DepreciationExpenseAccountId,
            LocationNote = locationNote,
            Status = FixedAssetStatuses.Active,
            AccumulatedDepreciation = 0m
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.FixedAssets.Add(asset);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "Another fixed asset with this code was created concurrently.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "fixed_asset.create",
                "FixedAsset",
                asset.Id,
                asset.LegalEntityId,
                null,
                new { asset.Code, asset.Name, asset.CostAmount, asset.SalvageAmount, asset.UsefulLifeMonths }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(asset.Version);
        return Results.Created($"/api/v1/fixed-assets/{asset.Id}", View(asset, entity.BaseCurrency));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database, IScopeAuthorizer scopeAuthorizer, ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal, HttpRequest request, Guid? legalEntityId, string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var entityId = AccountingRequest.RequireLegalEntityId(legalEntityId);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entityId, cancellationToken);

        var query = database.FixedAssets
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entityId);

        var normalizedStatus = (status ?? "").Trim().ToLowerInvariant();

        if (normalizedStatus.Length > 0)
        {
            query = query.Where(x => x.Status == normalizedStatus);
        }

        if (request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id > cursor);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), request.Limit(), cancellationToken);
        var currency = await BaseCurrencyAsync(legalEntities, tenantId, entityId, cancellationToken);
        var page = Paging.Meta(rows, hasMore, x => x.Id);

        return Results.Ok(new PageView<FixedAssetView>(rows.Select(asset => View(asset, currency)).ToList(), page));
    }

    internal static async Task<IResult> Get(
        Guid fixedAssetId, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities, ClaimsPrincipal principal, HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var asset = await RequireAssetAsync(database, tenantId, fixedAssetId, false, cancellationToken);

        await scopeAuthorizer.Demand(AccountingPermissions.Read, asset.LegalEntityId, cancellationToken);

        http.SetVersionHeader(asset.Version);
        return Results.Ok(View(asset, await BaseCurrencyAsync(legalEntities, tenantId, asset.LegalEntityId, cancellationToken)));
    }

    internal static async Task<IResult> RunDepreciation(
        FixedAssetDepreciationRunRequest request, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities, IDocumentNumbering numbering, IAuditTrail auditTrail,
        ClaimsPrincipal principal, HttpContext http, CancellationToken cancellationToken)
    {
        if (request is null || request.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A depreciation run requires a legal entity and an as-of date.");
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, request.LegalEntityId, cancellationToken);
        var entity = await Subledger.RequireActiveEntityForTenantAsync(legalEntities, tenantId, request.LegalEntityId, cancellationToken);

        var asOf = request.AsOfDate;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var assets = await database.FixedAssets
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == request.LegalEntityId && x.Status == FixedAssetStatuses.Active)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);
        var journalLines = new List<JournalLineInput>();
        var runLines = new List<FixedAssetDepreciationLineView>();
        var accountIds = assets
            .SelectMany(x => new[] { x.DepreciationExpenseAccountId, x.AccumulatedDepreciationAccountId })
            .Distinct()
            .ToList();
        var accounts = await LoadAccountsAsync(database, tenantId, request.LegalEntityId, accountIds, cancellationToken);

        foreach (var asset in assets)
        {
            var charge = Depreciation.ChargeThrough(asset, asOf);
            var accumulatedAfter = Amounts.RoundMoney(asset.AccumulatedDepreciation + charge);

            if (charge > 0)
            {
                journalLines.Add(Subledger.Debit(
                    accounts[asset.DepreciationExpenseAccountId],
                    charge,
                    $"Depreciation {asset.Code} {asset.Name}"));
                journalLines.Add(Subledger.Credit(
                    accounts[asset.AccumulatedDepreciationAccountId],
                    charge,
                    $"Accumulated depreciation {asset.Code}"));
            }

            runLines.Add(new FixedAssetDepreciationLineView(
                asset.Id,
                asset.Code,
                Format.Money(charge, entity.BaseCurrency),
                Format.Money(accumulatedAfter, entity.BaseCurrency)));

            var advanced = asset.LastDepreciatedThrough is null || asOf > asset.LastDepreciatedThrough.Value;

            if (charge > 0 || advanced)
            {
                var updated = asset with
                {
                    AccumulatedDepreciation = accumulatedAfter,
                    LastDepreciatedThrough = advanced ? asOf : asset.LastDepreciatedThrough,
                    Version = asset.Version + 1
                };
                database.Entry(asset).CurrentValues.SetValues(updated);
            }
        }

        Guid? journalEntryId = null;
        string? journalNumber = null;

        if (journalLines.Count > 0)
        {
            var journal = await Subledger.PostAsync(
                database,
                numbering,
                new SubledgerPosting(
                    tenantId,
                    request.LegalEntityId,
                    asOf,
                    entity.BaseCurrency,
                    $"Depreciation run {asOf:yyyy-MM-dd}",
                    new JournalSource(
                        "Accounting",
                        "fixed_asset_depreciation",
                        DeterministicId(request.LegalEntityId, asOf),
                        "fixed_asset_depreciated"),
                    journalLines,
                    $"depreciation:{request.LegalEntityId:N}:{asOf:yyyy-MM-dd}",
                    session.UserId,
                    AccountingRequestContext.CorrelationId(http),
                    DateTimeOffset.UtcNow),
                cancellationToken);
            journalEntryId = journal.Entry.Id;
            journalNumber = journal.Entry.Number;
        }

        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "fixed_asset.depreciation_run",
                "FixedAsset",
                request.LegalEntityId,
                request.LegalEntityId,
                null,
                new { asOfDate = asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), journalEntryId, assetCount = runLines.Count }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(new FixedAssetDepreciationRunView(
            request.LegalEntityId,
            asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            entity.BaseCurrency,
            journalEntryId,
            journalNumber,
            runLines));
    }

    internal static async Task<IResult> Retire(
        Guid fixedAssetId, FixedAssetRetireRequest request, AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer, ILegalEntityDirectory legalEntities, IAuditTrail auditTrail,
        ClaimsPrincipal principal, HttpContext http, CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var asset = await RequireAssetAsync(database, tenantId, fixedAssetId, true, cancellationToken);

        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, asset.LegalEntityId, cancellationToken);
        http.Request.RequireVersion(asset.Version);

        if (!string.Equals(asset.Status, FixedAssetStatuses.Active, StringComparison.Ordinal))
            throw new Rejection(RejectionCodes.ACCOUNTING_ASSET_NOT_ACTIVE, $"A fixed asset in status {asset.Status} cannot be retired.", "status", asset.Status);

        var reason = (request?.Reason ?? "").Trim();

        if (reason.Length is 0 or > 512)
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "retire requires a reason of at most 512 characters.", "reason", "Required, at most 512 characters.");

        var updated = asset with
        {
            Status = FixedAssetStatuses.Retired,
            Version = asset.Version + 1
        };
        database.Entry(asset).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "fixed_asset.retire",
                "FixedAsset",
                asset.Id,
                asset.LegalEntityId,
                new { status = asset.Status },
                new { updated.Status, reason }),
            cancellationToken);

        http.SetVersionHeader(updated.Version);
        return Results.Ok(View(updated, await BaseCurrencyAsync(legalEntities, tenantId, asset.LegalEntityId, cancellationToken)));
    }

    internal static async Task<IResult> Dispose(
        Guid fixedAssetId, FixedAssetDisposeRequest request, AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer, ILegalEntityDirectory legalEntities, IDocumentNumbering numbering,
        IAuditTrail auditTrail, ClaimsPrincipal principal, HttpContext http, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A disposal requires a date, proceeds amount, and proceeds account.");
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var asset = await RequireAssetAsync(database, tenantId, fixedAssetId, true, cancellationToken);

        await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, asset.LegalEntityId, cancellationToken);
        http.Request.RequireVersion(asset.Version);
        var entity = await legalEntities.GetForTenant(tenantId, asset.LegalEntityId, cancellationToken);

        if (!string.Equals(asset.Status, FixedAssetStatuses.Active, StringComparison.Ordinal)
            && !string.Equals(asset.Status, FixedAssetStatuses.Retired, StringComparison.Ordinal))
            throw new Rejection(RejectionCodes.ACCOUNTING_ASSET_NOT_ACTIVE, $"A fixed asset in status {asset.Status} cannot be disposed.", "status", asset.Status);

        var proceeds = ParseAmount(request.ProceedsAmount, "proceedsAmount", entity.BaseCurrency);

        if (request.Date < asset.PlacedInServiceDate)
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The disposal date may not precede the placed-in-service date.", "date", "On or after placedInServiceDate.");

        var accountsById = await AccountsAsync(
            database,
            tenantId,
            asset.LegalEntityId,
            [asset.AssetAccountId, asset.AccumulatedDepreciationAccountId, asset.DepreciationExpenseAccountId, request.ProceedsAccountId],
            cancellationToken);
        var charge = string.Equals(asset.Status, FixedAssetStatuses.Active, StringComparison.Ordinal)
            ? Depreciation.ChargeThrough(asset, request.Date)
            : 0m;
        var accumulatedTotal = Amounts.RoundMoney(asset.AccumulatedDepreciation + charge);
        var bookValue = Amounts.RoundMoney(asset.CostAmount - accumulatedTotal);
        var result = Amounts.RoundMoney(proceeds - bookValue);

        var journalLines = new List<JournalLineInput>();

        if (charge > 0)
        {
            journalLines.Add(Subledger.Debit(
                accountsById[asset.DepreciationExpenseAccountId],
                charge,
                $"Depreciation to disposal {asset.Code}"));
            journalLines.Add(Subledger.Credit(
                accountsById[asset.AccumulatedDepreciationAccountId],
                charge,
                $"Accumulated depreciation {asset.Code}"));
        }

        if (accumulatedTotal > 0)
        {
            journalLines.Add(Subledger.Debit(
                accountsById[asset.AccumulatedDepreciationAccountId],
                accumulatedTotal,
                $"Disposal accumulated depreciation reversal {asset.Code}"));
        }

        if (proceeds > 0)
        {
            journalLines.Add(Subledger.Debit(
                accountsById[request.ProceedsAccountId],
                proceeds,
                $"Disposal proceeds {asset.Code}"));
        }

        if (result > 0)
        {
            journalLines.Add(Subledger.Credit(
                accountsById[asset.DepreciationExpenseAccountId],
                result,
                $"Gain on disposal {asset.Code}"));
        }
        else if (result < 0)
        {
            journalLines.Add(Subledger.Debit(
                accountsById[asset.DepreciationExpenseAccountId],
                -result,
                $"Loss on disposal {asset.Code}"));
        }

        journalLines.Add(Subledger.Credit(
            accountsById[asset.AssetAccountId],
            asset.CostAmount,
            $"Disposal of {asset.Code}"));

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                tenantId,
                asset.LegalEntityId,
                request.Date,
                entity.BaseCurrency,
                $"Disposal {asset.Code}",
                new JournalSource(
                    "Accounting",
                    "fixed_asset",
                    asset.Id,
                    "fixed_asset_disposed"),
                journalLines,
                $"fixed-asset-disposal:{asset.Id:N}",
                session.UserId,
                AccountingRequestContext.CorrelationId(http),
                DateTimeOffset.UtcNow),
            cancellationToken);

        var updated = asset with
        {
            Status = FixedAssetStatuses.Disposed,
            AccumulatedDepreciation = accumulatedTotal,
            LastDepreciatedThrough = request.Date,
            DisposedAt = request.Date,
            DisposalProceeds = proceeds,
            Version = asset.Version + 1
        };
        database.Entry(asset).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "fixed_asset.dispose",
                "FixedAsset",
                asset.Id,
                asset.LegalEntityId,
                new { status = asset.Status },
                new { updated.Status, updated.DisposedAt, updated.DisposalProceeds, journalEntryId = journal.Entry.Id }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);
        return Results.Ok(View(updated, entity.BaseCurrency));
    }

    private static decimal ParseAmount(MoneyPayload? payload, string field, string baseCurrency)
    {
        var amount = AccountingFormat.ParseAmount(payload, field);
        Subledger.EnsureAmountCurrency(payload, baseCurrency, field);
        return amount;
    }

    private static async Task<FixedAsset> RequireAssetAsync(
        AccountingDbContext database, Guid tenantId, Guid fixedAssetId, bool tracking, CancellationToken cancellationToken)
    {
        IQueryable<FixedAsset> query = tracking ? database.FixedAssets : database.FixedAssets.AsNoTracking();

        return await query
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == fixedAssetId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No fixed asset matches the identifier.");
    }

    private static async Task<Dictionary<Guid, Account>> LoadAccountsAsync(
        AccountingDbContext database, Guid tenantId, Guid legalEntityId,
        IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken)
    {
        if (accountIds.Count == 0)
        {
            return [];
        }

        return await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId && accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
    }

    private static async Task<Dictionary<Guid, Account>> AccountsAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<Guid> accountIds,
        CancellationToken cancellationToken)
    {
        var ids = accountIds.Distinct().ToList();
        var accounts = await LoadAccountsAsync(database, tenantId, legalEntityId, ids, cancellationToken);

        foreach (var accountId in ids)
        {
            if (!accounts.TryGetValue(accountId, out var account))
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No account matches the identifier in this legal entity.", "accountId", accountId.ToString());

            if (!account.IsActive)
                throw new Rejection(RejectionCodes.ACCOUNTING_ACCOUNT_INACTIVE, $"Account {account.Code} is inactive.", "accountId", accountId.ToString());
        }

        return accounts;
    }

    private static async Task<string> BaseCurrencyAsync(
        ILegalEntityDirectory legalEntities, Guid tenantId, Guid legalEntityId, CancellationToken cancellationToken) =>
        (await legalEntities.GetForTenant(tenantId, legalEntityId, cancellationToken)).BaseCurrency;

    private static FixedAssetView View(FixedAsset asset, string baseCurrency) => new(
        asset.Id,
        asset.Code,
        asset.Name,
        asset.Category,
        asset.LegalEntityId,
        asset.AcquisitionDate,
        asset.PlacedInServiceDate,
        Format.Money(asset.CostAmount, baseCurrency),
        Format.Money(asset.SalvageAmount, baseCurrency),
        asset.UsefulLifeMonths,
        asset.AssetAccountId,
        asset.AccumulatedDepreciationAccountId,
        asset.DepreciationExpenseAccountId,
        asset.LocationNote,
        asset.Status,
        Format.Money(asset.AccumulatedDepreciation, baseCurrency),
        Format.Money(Amounts.RoundMoney(asset.CostAmount - asset.AccumulatedDepreciation), baseCurrency),
        asset.LastDepreciatedThrough,
        asset.DisposedAt,
        asset.DisposalProceeds is { } proceeds ? Format.Money(proceeds, baseCurrency) : null,
        asset.Version);

    private static Guid DeterministicId(Guid legalEntityId, DateOnly asOf)
    {
        var hash = System.Security.Cryptography.MD5.HashData(
            Encoding.UTF8.GetBytes($"fixed-asset-depreciation:{legalEntityId:N}:{asOf:yyyy-MM-dd}"));
        return new Guid(hash);
    }
}
