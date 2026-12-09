using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Reporting;

public sealed class ReportingDbContext(DbContextOptions<ReportingDbContext> options) : DbContext(options)
{
}
