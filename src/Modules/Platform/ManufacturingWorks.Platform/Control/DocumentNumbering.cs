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

        var series = await database.DocumentSeries
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.LegalEntityId == request.LegalEntityId
                    && x.TenantId == tenantId
                    && x.Module == request.Module
                    && x.DocumentType == request.DocumentType
                    && x.Year == year,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_MISSING, "No document series covers this legal entity, module, document type, and year.");

        var sequence = await Increment(series.Id, cancellationToken);

        if (sequence > 999_999)
        {
            throw new Rejection(RejectionCodes.PLATFORM_DOCUMENT_SERIES_EXHAUSTED, "The document series exhausted its six-digit sequence.");
        }

        var value = FormattableString.Invariant($"{series.Prefix}-{series.Year:D4}-{sequence:D6}");
        return new DocumentNumber(value, sequence);
    }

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
