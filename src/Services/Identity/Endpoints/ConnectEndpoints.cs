using System.Security.Claims;
using Hermes.Identity.Data;
using Hermes.Security;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Hermes.Identity.Endpoints;

public static class ConnectEndpoints
{
    public static IEndpointRouteBuilder MapConnectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/connect/authorize", [HttpMethods.Get, HttpMethods.Post], HandleAuthorizeAsync)
            .AllowAnonymous();

        endpoints.MapPost("/connect/token", HandleTokenAsync)
            .AllowAnonymous();

        endpoints.MapMethods("/connect/userinfo", [HttpMethods.Get, HttpMethods.Post], HandleUserInfo)
            .RequireAuthorization(p => p
                .AddAuthenticationSchemes(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser());

        endpoints.MapMethods("/connect/logout", [HttpMethods.Get, HttpMethods.Post], (Delegate)HandleLogoutAsync)
            .AllowAnonymous();

        endpoints.MapGet("/api/identity/workspaces", async (
            ClaimsPrincipal user,
            HermesIdentityDbContext db,
            CancellationToken ct) =>
        {
            var sub = user.FindFirst(Claims.Subject)?.Value;
            if (!Guid.TryParse(sub, out var userId))
                return Results.Unauthorized();

            var memberships = await (
                from m in db.WorkspaceMembers
                join w in db.Workspaces on m.WorkspaceId equals w.Id
                where m.UserId == userId
                select new { w.Id, w.Name, w.Slug, m.Role })
                .ToListAsync(ct);

            return Results.Ok(memberships);
        }).RequireAuthorization(p => p
            .AddAuthenticationSchemes(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
            .RequireAuthenticatedUser());

        return endpoints;
    }

    private static async Task<IResult> HandleAuthorizeAsync(
        HttpContext context,
        UserManager<HermesUser> userManager,
        HermesIdentityDbContext db)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        var authResult = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!authResult.Succeeded || authResult.Principal is null)
        {
            var returnUrl = context.Request.PathBase + context.Request.Path + context.Request.QueryString;
            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = returnUrl },
                [IdentityConstants.ApplicationScheme]);
        }

        var user = await userManager.GetUserAsync(authResult.Principal);
        if (user is null)
        {
            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = context.Request.PathBase + context.Request.Path + context.Request.QueryString },
                [IdentityConstants.ApplicationScheme]);
        }

        var requestedWorkspaceId = context.Request.Query["workspace_id"].FirstOrDefault();
        var membershipQuery = db.WorkspaceMembers.Where(m => m.UserId == user.Id);
        if (Guid.TryParse(requestedWorkspaceId, out var parsedWorkspaceId))
            membershipQuery = membershipQuery.Where(m => m.WorkspaceId == parsedWorkspaceId);

        var membership = await membershipQuery.OrderBy(m => m.CreatedAtUtc).FirstOrDefaultAsync();
        if (membership is null)
        {
            return Results.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.AccessDenied,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "User is not a member of the requested workspace."
                }),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        var principal = BuildUserPrincipal(user, membership, request.GetScopes());
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> HandleTokenAsync(
        HttpContext context,
        UserManager<HermesUser> userManager,
        HermesIdentityDbContext db,
        IOpenIddictApplicationManager appManager)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        if (request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType())
        {
            var authResult = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            var sub = authResult.Principal?.GetClaim(Claims.Subject);
            var user = sub is not null ? await userManager.FindByIdAsync(sub) : null;
            if (user is null)
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "The token is no longer valid."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            var workspaceClaim = authResult.Principal?.GetClaim(SecurityConstants.WorkspaceClaim);
            Guid.TryParse(workspaceClaim, out var workspaceId);
            var membership = await db.WorkspaceMembers
                .Where(m => m.UserId == user.Id && (workspaceId == Guid.Empty || m.WorkspaceId == workspaceId))
                .FirstOrDefaultAsync();

            if (membership is null)
            {
                return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            var scopes = authResult.Principal?.GetScopes() ?? request.GetScopes();
            var principal = BuildUserPrincipal(user, membership, scopes);
            return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        if (request.IsClientCredentialsGrantType())
        {
            var clientId = request.ClientId ?? throw new InvalidOperationException("ClientId is missing.");
            var application = await appManager.FindByClientIdAsync(clientId);
            if (application is null)
                return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

            var identity = new ClaimsIdentity(
                authenticationType: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,
                nameType: Claims.Name,
                roleType: Claims.Role);

            identity.SetClaim(Claims.Subject, await appManager.GetClientIdAsync(application) ?? clientId);
            identity.SetClaim(Claims.Name, await appManager.GetDisplayNameAsync(application) ?? clientId);
            identity.SetClaim(SecurityConstants.WorkspaceClaim, IdentitySeeder.DefaultWorkspaceId.ToString());
            identity.SetClaim(SecurityConstants.WorkspaceRoleClaim, SecurityConstants.WorkspaceRoles.Owner);
            identity.SetScopes(request.GetScopes());
            identity.SetResources(SecurityConstants.DefaultAudience);
            identity.SetDestinations(GetDestinations);

            return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        return Results.BadRequest(new { error = Errors.UnsupportedGrantType });
    }

    private static IResult HandleUserInfo(ClaimsPrincipal user) =>
        Results.Ok(new Dictionary<string, object?>
        {
            [Claims.Subject] = user.FindFirst(Claims.Subject)?.Value,
            [Claims.Name] = user.FindFirst(Claims.Name)?.Value,
            [Claims.Email] = user.FindFirst(Claims.Email)?.Value,
            [SecurityConstants.WorkspaceClaim] = user.FindFirst(SecurityConstants.WorkspaceClaim)?.Value,
            [SecurityConstants.WorkspaceRoleClaim] = user.FindFirst(SecurityConstants.WorkspaceRoleClaim)?.Value
        });

    private static async Task<IResult> HandleLogoutAsync(HttpContext context)
    {
        await context.SignOutAsync(IdentityConstants.ApplicationScheme);
        return Results.SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static ClaimsPrincipal BuildUserPrincipal(
        HermesUser user,
        WorkspaceMember membership,
        IEnumerable<string> requestedScopes)
    {
        var identity = new ClaimsIdentity(
            authenticationType: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,
            nameType: Claims.Name,
            roleType: Claims.Role);

        identity.SetClaim(Claims.Subject, user.Id.ToString());
        identity.SetClaim(Claims.Email, user.Email ?? string.Empty);
        identity.SetClaim(Claims.Name, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email ?? user.Id.ToString() : user.DisplayName);
        identity.SetClaim(Claims.Role, membership.Role);
        identity.SetClaim(SecurityConstants.WorkspaceClaim, membership.WorkspaceId.ToString());
        identity.SetClaim(SecurityConstants.WorkspaceRoleClaim, membership.Role);

        var grantedScopes = FilterScopesForWorkspaceRole(requestedScopes, membership.Role);
        identity.SetScopes(grantedScopes);
        identity.SetResources(SecurityConstants.DefaultAudience);
        identity.SetDestinations(GetDestinations);

        return new ClaimsPrincipal(identity);
    }

    private static IEnumerable<string> FilterScopesForWorkspaceRole(IEnumerable<string> requestedScopes, string role)
    {
        var isReadOnly = string.Equals(role, SecurityConstants.WorkspaceRoles.Viewer, StringComparison.OrdinalIgnoreCase);
        foreach (var scope in requestedScopes)
        {
            if (isReadOnly && scope is SecurityConstants.Scopes.PipelineWrite or SecurityConstants.Scopes.PipelineExecute or SecurityConstants.Scopes.McpAccess)
                continue;

            yield return scope;
        }
    }

    private static IEnumerable<string> GetDestinations(Claim claim)
    {
        switch (claim.Type)
        {
            case Claims.Name or Claims.Email or Claims.Role or SecurityConstants.WorkspaceClaim or SecurityConstants.WorkspaceRoleClaim:
                yield return Destinations.AccessToken;
                yield return Destinations.IdentityToken;
                yield break;
            default:
                yield return Destinations.AccessToken;
                yield break;
        }
    }
}
