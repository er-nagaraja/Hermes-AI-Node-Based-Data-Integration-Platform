using Hermes.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Hermes.Identity.Data;

public static class IdentitySeeder
{
    public static readonly Guid DefaultWorkspaceId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static async Task SeedAsync(IServiceProvider services, IConfiguration configuration, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HermesIdentityDbContext>();
        await db.Database.EnsureCreatedAsync(ct);

        await SeedWorkspaceAndUsersAsync(scope.ServiceProvider, db, ct);
        await SeedScopesAsync(scope.ServiceProvider, ct);
        await SeedApplicationsAsync(scope.ServiceProvider, configuration, ct);
    }

    private static async Task SeedWorkspaceAndUsersAsync(
        IServiceProvider sp,
        HermesIdentityDbContext db,
        CancellationToken ct)
    {
        if (!await db.Workspaces.AnyAsync(w => w.Id == DefaultWorkspaceId, ct))
        {
            db.Workspaces.Add(new Workspace
            {
                Id = DefaultWorkspaceId,
                Name = "Default Workspace",
                Slug = "default"
            });
            await db.SaveChangesAsync(ct);
        }

        var userManager = sp.GetRequiredService<UserManager<HermesUser>>();
        await EnsureUserAsync(userManager, db, "admin@hermes.local", "Hermes Admin", "HermesDev!123", SecurityConstants.WorkspaceRoles.Owner, ct);
        await EnsureUserAsync(userManager, db, "viewer@hermes.local", "Hermes Viewer", "HermesDev!123", SecurityConstants.WorkspaceRoles.Viewer, ct);
    }

    private static async Task EnsureUserAsync(
        UserManager<HermesUser> userManager,
        HermesIdentityDbContext db,
        string email,
        string displayName,
        string password,
        string workspaceRole,
        CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            user = new HermesUser
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = displayName
            };
            var result = await userManager.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Failed to seed user '{email}': {string.Join("; ", result.Errors.Select(e => e.Description))}");
            }
        }

        if (!await db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == DefaultWorkspaceId && m.UserId == user.Id, ct))
        {
            db.WorkspaceMembers.Add(new WorkspaceMember
            {
                Id = Guid.NewGuid(),
                WorkspaceId = DefaultWorkspaceId,
                UserId = user.Id,
                Role = workspaceRole
            });
            await db.SaveChangesAsync(ct);
        }
    }

    private static async Task SeedScopesAsync(IServiceProvider sp, CancellationToken ct)
    {
        var scopeManager = sp.GetRequiredService<IOpenIddictScopeManager>();

        string[] scopes =
        [
            SecurityConstants.Scopes.Api,
            SecurityConstants.Scopes.Workspace,
            SecurityConstants.Scopes.PipelineRead,
            SecurityConstants.Scopes.PipelineWrite,
            SecurityConstants.Scopes.PipelineExecute,
            SecurityConstants.Scopes.AgentChat,
            SecurityConstants.Scopes.McpAccess
        ];

        foreach (var scopeName in scopes)
        {
            if (await scopeManager.FindByNameAsync(scopeName, ct) is null)
            {
                await scopeManager.CreateAsync(new OpenIddictScopeDescriptor
                {
                    Name = scopeName,
                    DisplayName = scopeName,
                    Resources = { SecurityConstants.DefaultAudience }
                }, ct);
            }
        }
    }

    private static async Task SeedApplicationsAsync(
        IServiceProvider sp,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var appManager = sp.GetRequiredService<IOpenIddictApplicationManager>();
        var webOrigin = (configuration["Oidc:WebOrigin"] ?? "http://localhost:8080").TrimEnd('/');

        var existingWebApp = await appManager.FindByClientIdAsync("hermes-web", ct);
        if (existingWebApp is null)
        {
            await appManager.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = "hermes-web",
                ClientType = ClientTypes.Public,
                ConsentType = ConsentTypes.Implicit,
                DisplayName = "Hermes Web UI",
                RedirectUris = { new Uri($"{webOrigin}/authentication/login-callback") },
                PostLogoutRedirectUris = { new Uri($"{webOrigin}/authentication/logout-callback") },
                Permissions =
                {
                    Permissions.Endpoints.Authorization,
                    Permissions.Endpoints.Token,
                    Permissions.Endpoints.EndSession,
                    Permissions.GrantTypes.AuthorizationCode,
                    Permissions.GrantTypes.RefreshToken,
                    Permissions.ResponseTypes.Code,
                    Permissions.Scopes.Email,
                    Permissions.Scopes.Profile,
                    Permissions.Scopes.Roles,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.Api,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.Workspace,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.PipelineRead,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.PipelineWrite,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.PipelineExecute,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.AgentChat,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.McpAccess
                },
                Requirements =
                {
                    Requirements.Features.ProofKeyForCodeExchange
                }
            }, ct);
        }
        else
        {
            var mcpPermission = Permissions.Prefixes.Scope + SecurityConstants.Scopes.McpAccess;
            var descriptor = new OpenIddictApplicationDescriptor();
            await appManager.PopulateAsync(descriptor, existingWebApp, ct);
            if (!descriptor.Permissions.Contains(mcpPermission))
            {
                descriptor.Permissions.Add(mcpPermission);
                await appManager.UpdateAsync(existingWebApp, descriptor, ct);
            }
        }

        if (await appManager.FindByClientIdAsync("hermes-service", ct) is null)
        {
            var serviceSecret = configuration["Oidc:ServiceClientSecret"] ?? "hermes-service-dev-secret";
            await appManager.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = "hermes-service",
                ClientSecret = serviceSecret,
                ClientType = ClientTypes.Confidential,
                ConsentType = ConsentTypes.Implicit,
                DisplayName = "Hermes Internal & MCP Service Client",
                Permissions =
                {
                    Permissions.Endpoints.Token,
                    Permissions.GrantTypes.ClientCredentials,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.Api,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.Workspace,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.PipelineRead,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.PipelineWrite,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.PipelineExecute,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.AgentChat,
                    Permissions.Prefixes.Scope + SecurityConstants.Scopes.McpAccess
                }
            }, ct);
        }
    }
}
