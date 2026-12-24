using System.Data;
using System.Data.Common;
using System.Globalization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Control;

public sealed class DocumentNumbering(PlatformDbContext database, IHttpContextAccessor accessor) : IDocumentNumbering
{
    public async Task<DocumentNumber> Allocate(DocumentNumberRequest request, CancellationToken cancellationToken)
    {
        var tenantId = await ResolveTenantIdAsync(request, cancellationToken);

        var timeZone = await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.Id == request.LegalEntityId && x.TenantId == tenantId)
            .Select(x => x.TimeZone)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The legal entity does not exist.");

        var now = DateTimeOffset.UtcNow;
        var year = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? TimeZoneInfo.ConvertTime(now, zone).Year
            : now.Year;

        var ownsTransaction = database.Database.CurrentTransaction is null;
        IDbContextTransaction? ownedTransaction = ownsTransaction
            ? await database.Database.BeginTransactionAsync(cancellationToken)
            : null;

        try
        {
            var series = await FindSeriesAsync(request, tenantId, year, cancellationToken);

            if (series is null)
            {
                var prior = await database.DocumentSeries
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId
                        && x.LegalEntityId == request.LegalEntityId
                        && x.Module == request.Module
                        && x.DocumentType == request.DocumentType
                        && x.Year < year)
                    .OrderByDescending(x => x.Year)
                    .FirstOrDefaultAsync(cancellationToken);

                string prefix;
                bool financial;

                if (prior is not null)
                {
                    prefix = prior.Prefix;
                    financial = prior.Financial;
                }
                else if (!DocumentSeriesProvisioning.TryGetDefault(request.Module, request.DocumentType, out prefix, out financial))
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_DOCUMENT_SERIES_MISSING,
                        "No document series covers this legal entity, module, document type, and year.");
                }

                var newId = Guid.NewGuid();

                await database.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO platform.document_series
                        (id, tenant_id, legal_entity_id, version, module, document_type, prefix, year, next_number, financial)
                    VALUES
                        ({newId}, {tenantId}, {request.LegalEntityId}, 1, {request.Module}, {request.DocumentType}, {prefix}, {year}, 1, {financial})
                    ON CONFLICT (tenant_id, module, document_type, legal_entity_id, year) DO NOTHING
                    """,
                    cancellationToken);

                series = await FindSeriesAsync(request, tenantId, year, cancellationToken)
                    ?? throw new Rejection(
                        RejectionCodes.PLATFORM_DOCUMENT_SERIES_MISSING,
                        "No document series covers this legal entity, module, document type, and year.");
            }

            var sequence = await Increment(series.Id, cancellationToken);

            if (sequence > 99_999_999)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_DOCUMENT_SERIES_EXHAUSTED,
                    "The document series exhausted its eight-digit sequence.");
            }

            var value = FormattableString.Invariant($"{series.Prefix}-{series.Year:D4}-{sequence:D8}");

            if (ownedTransaction is not null)
            {
                await ownedTransaction.CommitAsync(cancellationToken);
            }

            return new DocumentNumber(value, sequence);
        }
        catch
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.RollbackAsync(cancellationToken);
            }

            throw;
        }
        finally
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.DisposeAsync();
            }
        }
    }

    public async Task<DocumentNumber> AllocateWithinTransaction(
        DocumentNumberRequest request,
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        var tenantId = await ResolveTenantIdAsync(request, connection, transaction, cancellationToken);

        var timeZone = await ScalarAsync<string>(
            connection,
            transaction,
            "SELECT time_zone FROM platform.legal_entities WHERE id = @legalEntityId AND tenant_id = @tenantId",
            cancellationToken,
            ("legalEntityId", request.LegalEntityId),
            ("tenantId", tenantId))
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The legal entity does not exist.");

        var now = DateTimeOffset.UtcNow;
        var year = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? TimeZoneInfo.ConvertTime(now, zone).Year
            : now.Year;

        var series = await FindSeriesOnAsync(connection, transaction, request, tenantId, year, cancellationToken);

        if (series is null)
        {
            var prior = await FindPriorSeriesOnAsync(connection, transaction, request, tenantId, year, cancellationToken);

            string prefix;
            bool financial;

            if (prior is { } priorRow)
            {
                prefix = priorRow.Prefix;
                financial = priorRow.Financial;
            }
            else if (!DocumentSeriesProvisioning.TryGetDefault(request.Module, request.DocumentType, out prefix, out financial))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_DOCUMENT_SERIES_MISSING,
                    "No document series covers this legal entity, module, document type, and year.");
            }

            await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO platform.document_series
                    (id, tenant_id, legal_entity_id, version, module, document_type, prefix, year, next_number, financial)
                VALUES
                    (@id, @tenantId, @legalEntityId, 1, @module, @documentType, @prefix, @year, 1, @financial)
                ON CONFLICT (tenant_id, module, document_type, legal_entity_id, year) DO NOTHING
                """,
                cancellationToken,
                ("id", Guid.NewGuid()),
                ("tenantId", tenantId),
                ("legalEntityId", request.LegalEntityId),
                ("module", request.Module),
                ("documentType", request.DocumentType),
                ("prefix", prefix),
                ("year", year),
                ("financial", financial));

            series = await FindSeriesOnAsync(connection, transaction, request, tenantId, year, cancellationToken)
                ?? throw new Rejection(
                    RejectionCodes.PLATFORM_DOCUMENT_SERIES_MISSING,
                    "No document series covers this legal entity, module, document type, and year.");
        }

        var sequence = await ScalarAsync<int>(
            connection,
            transaction,
            "UPDATE platform.document_series SET next_number = next_number + 1 WHERE id = @id RETURNING next_number - 1",
            cancellationToken,
            ("id", series.Value.Id));

        if (sequence > 99_999_999)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_DOCUMENT_SERIES_EXHAUSTED,
                "The document series exhausted its eight-digit sequence.");
        }

        return new DocumentNumber(
            FormattableString.Invariant($"{series.Value.Prefix}-{series.Value.Year:D4}-{sequence:D8}"),
            sequence);
    }

    private async Task<Guid> ResolveTenantIdAsync(
        DocumentNumberRequest request,
        CancellationToken cancellationToken)
    {
        if (request.TenantId is { } requested && requested != Guid.Empty)
        {
            return requested;
        }

        if (accessor.HttpContext is { } context)
        {
            return context.User.Session().RequiredTenantId;
        }

        var tenantId = await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.Id == request.LegalEntityId)
            .Select(x => (Guid?)x.TenantId)
            .FirstOrDefaultAsync(cancellationToken);

        return tenantId
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no tenant context.");
    }

    private async Task<Guid> ResolveTenantIdAsync(
        DocumentNumberRequest request,
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (request.TenantId is { } requested && requested != Guid.Empty)
        {
            return requested;
        }

        if (accessor.HttpContext is { } context)
        {
            return context.User.Session().RequiredTenantId;
        }

        var tenantId = await ScalarAsync<Guid>(
            connection,
            transaction,
            "SELECT tenant_id FROM platform.legal_entities WHERE id = @legalEntityId",
            cancellationToken,
            ("legalEntityId", request.LegalEntityId));

        return tenantId == Guid.Empty
            ? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no tenant context.")
            : tenantId;
    }

    private readonly record struct SeriesRow(Guid Id, string Prefix, int Year, bool Financial);

    private static async Task<SeriesRow?> FindSeriesOnAsync(
        DbConnection connection,
        DbTransaction transaction,
        DocumentNumberRequest request,
        Guid tenantId,
        int year,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(
            connection,
            transaction,
            """
            SELECT id, prefix, year, financial FROM platform.document_series
            WHERE tenant_id = @tenantId AND legal_entity_id = @legalEntityId AND module = @module AND document_type = @documentType AND year = @year
            """,
            ("tenantId", tenantId),
            ("legalEntityId", request.LegalEntityId),
            ("module", request.Module),
            ("documentType", request.DocumentType),
            ("year", year));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        return await reader.ReadAsync(cancellationToken)
            ? new SeriesRow(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetBoolean(3))
            : null;
    }

    private static async Task<SeriesRow?> FindPriorSeriesOnAsync(
        DbConnection connection,
        DbTransaction transaction,
        DocumentNumberRequest request,
        Guid tenantId,
        int year,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(
            connection,
            transaction,
            """
            SELECT id, prefix, year, financial FROM platform.document_series
            WHERE tenant_id = @tenantId AND legal_entity_id = @legalEntityId AND module = @module AND document_type = @documentType AND year < @year
            ORDER BY year DESC LIMIT 1
            """,
            ("tenantId", tenantId),
            ("legalEntityId", request.LegalEntityId),
            ("module", request.Module),
            ("documentType", request.DocumentType),
            ("year", year));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        return await reader.ReadAsync(cancellationToken)
            ? new SeriesRow(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetBoolean(3))
            : null;
    }

    private static DbCommand CreateCommand(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;

        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private static async Task ExecuteAsync(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql, parameters);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<T?> ScalarAsync<T>(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql, parameters);
        var value = await command.ExecuteScalarAsync(cancellationToken);

        return value is null or DBNull ? default : (T)value;
    }

    private Task<DocumentSeries?> FindSeriesAsync(
        DocumentNumberRequest request,
        Guid tenantId,
        int year,
        CancellationToken cancellationToken) =>
        database.DocumentSeries
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.LegalEntityId == request.LegalEntityId
                    && x.TenantId == tenantId
                    && x.Module == request.Module
                    && x.DocumentType == request.DocumentType
                    && x.Year == year,
                cancellationToken);

    private async Task<int> Increment(Guid seriesId, CancellationToken cancellationToken)
    {
        var connection = database.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;

        if (openedHere)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE platform.document_series SET next_number = next_number + 1 WHERE id = @id RETURNING next_number - 1";
            command.Transaction = database.Database.CurrentTransaction?.GetDbTransaction();

            var parameter = command.CreateParameter();
            parameter.ParameterName = "id";
            parameter.Value = seriesId;
            command.Parameters.Add(parameter);

            var allocated = await command.ExecuteScalarAsync(cancellationToken);

            if (allocated is null or DBNull)
            {
                throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_MISSING, "The document series no longer exists.");
            }

            return Convert.ToInt32(allocated, CultureInfo.InvariantCulture);
        }
        finally
        {
            if (openedHere)
            {
                await connection.CloseAsync();
            }
        }
    }
}
