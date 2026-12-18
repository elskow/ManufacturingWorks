using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Reporting;

public sealed record KpiDefinition
{
    public string Code { get; init; } = "";
    public string Formula { get; init; } = "";
    public string SourceModule { get; init; } = "";
    public string Grain { get; init; } = "";
    public int RefreshIntervalSeconds { get; init; }
    public int Version { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed class ReportingDbContext(DbContextOptions<ReportingDbContext> options) : DbContext(options)
{
    private static readonly DateTimeOffset SeededAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public DbSet<KpiDefinition> KpiDefinitions => Set<KpiDefinition>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("reporting");

        modelBuilder.Entity<KpiDefinition>(entity =>
        {
            entity.ToTable("kpi_definitions");
            entity.HasKey(x => x.Code);
            entity.Property(x => x.Code).HasMaxLength(64);
            entity.Property(x => x.Formula).HasMaxLength(512);
            entity.Property(x => x.SourceModule).HasMaxLength(32);
            entity.Property(x => x.Grain).HasMaxLength(64);
            entity.HasData(
                new KpiDefinition
                {
                    Code = "supplier_on_time_delivery",
                    Formula = "on_time_receipts / posted_receipts * 100",
                    SourceModule = "Procurement",
                    Grain = "supplier-month",
                    RefreshIntervalSeconds = 300,
                    Version = 1,
                    UpdatedAt = SeededAt,
                },
                new KpiDefinition
                {
                    Code = "production_yield",
                    Formula = "total_output / total_actual_input * 100",
                    SourceModule = "Manufacturing",
                    Grain = "production-order",
                    RefreshIntervalSeconds = 300,
                    Version = 1,
                    UpdatedAt = SeededAt,
                },
                new KpiDefinition
                {
                    Code = "scrap_rate",
                    Formula = "scrap_quantity / planned_output_quantity * 100",
                    SourceModule = "Manufacturing",
                    Grain = "production-order-operation",
                    RefreshIntervalSeconds = 300,
                    Version = 1,
                    UpdatedAt = SeededAt,
                });
        });

        SnakeCaseNaming.Apply(modelBuilder);
    }
}
