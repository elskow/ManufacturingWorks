using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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

        group.MapPost("/user-invitations/{invitationId:guid}/accept", Invitations.Accept.Handle)
            .Produces<MembershipView>()
            .AllowAnonymous();

        group.MapGet("/user-invitations", Invitations.List.Handle)
            .Produces<PageView<InvitationView>>()
            .WithPaging()
            .WithQueryParameter("tenantId", format: "uuid")
            .WithQueryParameter("status");
        group.MapPost("/user-invitations", Invitations.Create.Handle)
            .Produces<InvitationView>(StatusCodes.Status201Created);
        group.MapPost("/invitations/{invitationId:guid}/revoke", Invitations.Revoke.Handle)
            .Produces<InvitationView>();

        group.MapGet("/memberships", Memberships.List.Handle)
            .Produces<PageView<MembershipView>>()
            .WithPaging();
        group.MapPost("/memberships", Memberships.Create.Handle)
            .Produces<MembershipView>(StatusCodes.Status201Created);
        group.MapPost("/memberships/{membershipId:guid}/suspend", Memberships.Suspend.Handle)
            .Produces<MembershipView>();
        group.MapPost("/memberships/{membershipId:guid}/reactivate", Memberships.Reactivate.Handle)
            .Produces<MembershipView>();

        group.MapGet("/role-assignments", RoleAssignments.List.Handle)
            .Produces<PageView<RoleAssignmentView>>()
            .WithPaging()
            .WithQueryParameter("membershipId", format: "uuid")
            .WithQueryParameter("userId", format: "uuid")
            .WithQueryParameter("scopeType")
            .WithQueryParameter("scopeId", format: "uuid");
        group.MapPost("/role-assignments", RoleAssignments.Create.Handle)
            .Produces<RoleAssignmentView>(StatusCodes.Status201Created);
        group.MapDelete("/role-assignments/{roleAssignmentId:guid}", RoleAssignments.Delete.Handle)
            .Produces(StatusCodes.Status204NoContent);

        group.MapGet("/roles", CatalogEndpoints.ListRoles.Handle)
            .Produces<RoleCatalogView>();
        group.MapGet("/permissions", CatalogEndpoints.ListPermissions.Handle)
            .Produces<PermissionCatalogView>();
        group.MapPost("/permissions", CatalogEndpoints.CreatePermission.Handle);

        group.MapPatch("/users/{userId:guid}", Users.Update.Handle)
            .Produces<UserView>();
        group.MapPost("/users/{userId:guid}/deactivate", Users.Deactivate.Handle)
            .Produces<UserView>();
        group.MapPost("/users/{userId:guid}/unlock", Users.Unlock.Handle)
            .Produces<UserView>();
        group.MapGet("/users/{userId:guid}/sessions", UserSessions.List.Handle)
            .Produces<PageView<SessionView>>()
            .WithPaging();
        group.MapDelete("/users/{userId:guid}/sessions/{sessionId:guid}", UserSessions.Revoke.Handle)
            .Produces(StatusCodes.Status204NoContent);
        group.MapPost("/users/{userId:guid}/sessions/revoke-all", UserSessions.RevokeAll.Handle)
            .Produces(StatusCodes.Status204NoContent);
        group.MapPost("/users/{userId:guid}/reactivate", Users.Reactivate.Handle)
            .Produces<UserView>();
        group.MapGet("/users/current/totp/status", Users.CurrentTotpStatus.Handle)
            .Produces<Users.TotpStatusView>();
        group.MapPost("/users/current/totp/enroll", Users.EnrollTotp.Handle)
            .Produces<Users.TotpEnrollmentView>();
        group.MapPost("/users/current/totp/confirm", Users.ConfirmTotp.Handle)
            .Produces<Users.TotpConfirmationView>();
        group.MapPost("/users/{userId:guid}/totp/reset", Users.ResetTotp.Handle)
            .Produces(StatusCodes.Status204NoContent);

        return app;
    }
}
