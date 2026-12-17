using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.SharedKernel;

public static class DatabaseErrors
{
    private const string UniqueViolation = "23505";

    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: UniqueViolation };

    public static string? UniqueViolationConstraint(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: UniqueViolation } violation
            ? violation.ConstraintName
            : null;
}
