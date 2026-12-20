using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Platform.Access;

public static class AccessModule
{
    public static IServiceCollection AddAccessModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<SessionValidator>();
        services.AddScoped<IMembershipDirectory, MembershipDirectory>();
        services.AddSingleton(_ => configuration.GetSection("Email").Get<EmailOptions>() ?? new EmailOptions());
        services.AddScoped<IInvitationMailer, SmtpInvitationMailer>();
        SessionValidation.Configure(services);

        return services;
    }

    public static IEndpointRouteBuilder MapAccessModule(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").RequireAuthorization();

        group.MapPost("/user-invitations/{invitationId:guid}/accept", Invitations.Accept.Handle).AllowAnonymous();

        group.MapGet("/user-invitations", Invitations.List.Handle);
        group.MapPost("/user-invitations", Invitations.Create.Handle);
        group.MapDelete("/user-invitations/{invitationId:guid}", Invitations.Revoke.Handle);

        group.MapGet("/memberships", Memberships.List.Handle);
        group.MapPost("/memberships", Memberships.Create.Handle);
        group.MapPost("/memberships/{membershipId:guid}/suspend", Memberships.Suspend.Handle);
        group.MapPost("/memberships/{membershipId:guid}/reactivate", Memberships.Reactivate.Handle);

        group.MapGet("/role-assignments", RoleAssignments.List.Handle);
        group.MapPost("/role-assignments", RoleAssignments.Create.Handle);
        group.MapDelete("/role-assignments/{roleAssignmentId:guid}", RoleAssignments.Delete.Handle);

        group.MapGet("/roles", CatalogEndpoints.ListRoles.Handle);
        group.MapGet("/permissions", CatalogEndpoints.ListPermissions.Handle);
        group.MapPost("/permissions", CatalogEndpoints.CreatePermission.Handle);

        group.MapPatch("/users/{userId:guid}", Users.Update.Handle);
        group.MapPost("/users/{userId:guid}/deactivate", Users.Deactivate.Handle);
        group.MapPost("/users/{userId:guid}/reactivate", Users.Reactivate.Handle);
        group.MapGet("/users/current/totp/status", Users.CurrentTotpStatus.Handle);
        group.MapPost("/users/current/totp/enroll", Users.EnrollTotp.Handle);
        group.MapPost("/users/current/totp/confirm", Users.ConfirmTotp.Handle);
        group.MapPost("/users/{userId:guid}/totp/reset", Users.ResetTotp.Handle);

        return app;
    }
}
