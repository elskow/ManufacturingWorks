using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionPlanEndpoints
{
    private static List<InspectionCharacteristic> Characteristics(
        Guid tenantId,
        Guid revisionId,
        IReadOnlyList<PreparedCharacteristic> prepared) =>
        prepared.Select(x => new InspectionCharacteristic
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RevisionId = revisionId,
            LineNumber = x.LineNumber,
            Code = x.Code,
            Uom = x.Uom,
            CharacteristicType = x.CharacteristicType,
            LowerLimit = x.LowerLimit,
            UpperLimit = x.UpperLimit,
            Precision = x.Precision,
        }).ToList();
}
