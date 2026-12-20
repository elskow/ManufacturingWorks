using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.SharedKernel;

public static class DatabaseErrors
{
    private const string UniqueViolation = "23505";
    private const string ExclusionViolation = "23P01";

    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: UniqueViolation };

    public static string? UniqueViolationConstraint(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: UniqueViolation } violation
            ? violation.ConstraintName
            : null;

    public static bool IsExclusionViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException { SqlState: ExclusionViolation, ConstraintName: var actual }
        && string.Equals(actual, constraintName, StringComparison.Ordinal);
}
