using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Identity;

public static class BootstrapOperator
{
    public static async Task EnsureBootstrapOperatorAsync(this IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var email = configuration["Bootstrap:Email"]?.Trim().ToLowerInvariant();
        var password = configuration["Bootstrap:Password"];

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
        {
            return;
        }

        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();

        if (await database.Users.AnyAsync())
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var user = new AppUser
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashing>().Hash(password),
            IsActive = true,
            CreatedAt = now,
        };

        database.Users.Add(user);
        database.RoleAssignments.Add(new RoleAssignment
        {
            Id = Guid.NewGuid(),
            MembershipId = null,
            UserId = user.Id,
            RoleCode = "platform-operator",
            ScopeType = "platform",
            ScopeId = null,
            EffectiveFrom = now,
            CreatedAt = now,
        });

        await database.SaveChangesAsync();
    }
}
