using System.Data;
using System.Globalization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Control;

public sealed class DocumentNumbering(PlatformDbContext database, IHttpContextAccessor accessor) : IDocumentNumbering
{
    public async Task<DocumentNumber> Allocate(DocumentNumberRequest request, CancellationToken cancellationToken)
    {
        var session = accessor.HttpContext?.User.Session()
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The call carries no session.");

        var tenantId = session.RequiredTenantId;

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
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw new Rejection(
                        RejectionCodes.PLATFORM_DOCUMENT_SERIES_MISSING,
                        "No document series covers this legal entity, module, document type, and year.");

                var newId = Guid.NewGuid();

                await database.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO platform.document_series
                        (id, tenant_id, legal_entity_id, version, module, document_type, prefix, year, next_number, financial)
                    VALUES
                        ({newId}, {tenantId}, {request.LegalEntityId}, 1, {request.Module}, {request.DocumentType}, {prior.Prefix}, {year}, 1, {prior.Financial})
                    ON CONFLICT (tenant_id, module, document_type, legal_entity_id, year) DO NOTHING
                    """,
                    cancellationToken);

                series = await FindSeriesAsync(request, tenantId, year, cancellationToken)
                    ?? throw new Rejection(
                        RejectionCodes.PLATFORM_DOCUMENT_SERIES_MISSING,
                        "No document series covers this legal entity, module, document type, and year.");
            }

            var sequence = await Increment(series.Id, cancellationToken);

            if (sequence > 999_999)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_DOCUMENT_SERIES_EXHAUSTED,
                    "The document series exhausted its six-digit sequence.");
            }

            var value = FormattableString.Invariant($"{series.Prefix}-{series.Year:D4}-{sequence:D6}");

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
