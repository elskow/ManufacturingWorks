using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Quality;

internal sealed record CertificateSnapshotResult(
    string CharacteristicCode,
    string CharacteristicType,
    string Uom,
    string? LowerLimit,
    string? UpperLimit,
    string? MeasuredValue,
    string? Observation,
    bool Passed,
    string? EquipmentCode,
    int SampleNumber = 1);

internal sealed record CertificateSnapshot(
    string LegalEntityName,
    string ItemCode,
    string ItemName,
    string? LotCode,
    string InspectionNumber,
    IReadOnlyList<CertificateSnapshotResult> Results,
    IReadOnlyList<string> EquipmentCodes);

internal sealed record CertificateOfAnalysisView(
    Guid Id,
    Guid LegalEntityId,
    string? Number,
    Guid InspectionId,
    Guid LotId,
    Guid ItemId,
    string Status,
    DateTimeOffset? IssuedAt,
    Guid? IssuedByUserId,
    DateTimeOffset? VoidedAt,
    string? VoidReason,
    CertificateSnapshot Snapshot,
    DateTimeOffset CreatedAt,
    int Version);

internal sealed record CreateCertificateRequest(Guid? LotId);

internal sealed record VoidCertificateRequest(string? Reason);

internal static class CertificateViews
{
    private static readonly CertificateSnapshot EmptySnapshot = new("", "", "", null, "", [], []);

    internal static Task<CertificateOfAnalysis?> FindAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid certificateId,
        CancellationToken cancellationToken) =>
        database.CertificatesOfAnalysis
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == certificateId, cancellationToken);

    internal static async Task<CertificateOfAnalysis?> LockAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid certificateId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.certificates_of_analysis
            WHERE tenant_id = {tenantId} AND id = {certificateId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.CertificatesOfAnalysis
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == certificateId, cancellationToken);
    }

    internal static CertificateOfAnalysisView View(CertificateOfAnalysis certificate) => new(
        certificate.Id,
        certificate.LegalEntityId,
        certificate.Number,
        certificate.InspectionId,
        certificate.LotId,
        certificate.ItemId,
        certificate.Status,
        certificate.IssuedAt,
        certificate.IssuedByUserId,
        certificate.VoidedAt,
        certificate.VoidReason,
        CertificateSnapshots.Deserialize(certificate.SnapshotJson) ?? EmptySnapshot,
        certificate.CreatedAt,
        certificate.Version);
}
