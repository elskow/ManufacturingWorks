using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal sealed record UomCreateRequest(string? Code, string? Name);
internal static class UomsCreateEndpoint
{
    internal static async Task<IResult> Handle(
        UomCreateRequest request,
        MasterDataDbContext database,
        HttpContext httpContext,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.UomManage);

        var code = MasterDataSupport.Code(request.Code);
        var name = MasterDataSupport.Name(request.Name, 80);

        var uom = new Uom
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Version = 1,
            Code = code,
            Name = name,
            IsActive = true,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.Uoms.Add(uom);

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
            new AuditEntry("uom.create", "uom", uom.Id, Guid.Empty, null, MasterDataSupport.UomView(uom)),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        httpContext.SetVersionHeader(uom.Version);
        return Results.Created($"/api/v1/uoms/{uom.Id}", MasterDataSupport.UomView(uom));
    }
}
