using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Hermes.Security;

public sealed record WorkspaceContext(Guid WorkspaceId, string? UserId, string? WorkspaceRole);

public interface IWorkspaceContextAccessor
{
    WorkspaceContext? Current { get; }
}

internal sealed class WorkspaceContextAccessor : IWorkspaceContextAccessor
{
    public WorkspaceContext? Current { get; set; }
}

public static class HermesSecurityExtensions
{
    public static IServiceCollection AddHermesJwtAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var issuer = configuration["Oidc:Issuer"] ?? "http://localhost:8080/";
        var internalAuthority = configuration["Oidc:InternalAuthority"];
        var metadataAddress = configuration["Oidc:MetadataAddress"]
            ?? $"{(string.IsNullOrWhiteSpace(internalAuthority) ? issuer : internalAuthority).TrimEnd('/')}/.well-known/openid-configuration";
        var audience = configuration["Oidc:Audience"] ?? SecurityConstants.DefaultAudience;

        services.AddScoped<WorkspaceContextAccessor>();
        services.AddScoped<IWorkspaceContextAccessor>(sp => sp.GetRequiredService<WorkspaceContextAccessor>());

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = issuer;
                options.MetadataAddress = metadataAddress;
                options.RequireHttpsMetadata = !environment.IsDevelopment();
                options.MapInboundClaims = false;
                if (!string.IsNullOrWhiteSpace(internalAuthority))
                {
                    options.BackchannelHttpHandler = new InternalOidcBackchannelHandler(
                        new Uri(issuer),
                        new Uri(internalAuthority));
                }
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuers = [issuer, issuer.TrimEnd('/')],
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateLifetime = true,
                    NameClaimType = "name",
                    RoleClaimType = "role"
                };
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];
                        var path = context.HttpContext.Request.Path;
                        if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                        {
                            context.Token = accessToken;
                        }
                        return Task.CompletedTask;
                    }
                };
            });

        return services;
    }

    public static IServiceCollection AddHermesAuthorizationPolicies(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy(SecurityConstants.Policies.AuthenticatedUser, policy =>
                policy.RequireAuthenticatedUser())
            .AddPolicy(SecurityConstants.Policies.PipelineRead, policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(ctx =>
                    HasScope(ctx.User, SecurityConstants.Scopes.PipelineRead)))
            .AddPolicy(SecurityConstants.Policies.PipelineWrite, policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(ctx =>
                    HasScope(ctx.User, SecurityConstants.Scopes.PipelineWrite)
                    && HasWorkspaceRole(ctx.User, SecurityConstants.WorkspaceRoles.Owner, SecurityConstants.WorkspaceRoles.Editor)))
            .AddPolicy(SecurityConstants.Policies.PipelineExecute, policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(ctx =>
                    HasScope(ctx.User, SecurityConstants.Scopes.PipelineExecute)
                    && HasWorkspaceRole(ctx.User, SecurityConstants.WorkspaceRoles.Owner, SecurityConstants.WorkspaceRoles.Editor)))
            .AddPolicy(SecurityConstants.Policies.AgentChat, policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(ctx =>
                    HasScope(ctx.User, SecurityConstants.Scopes.AgentChat)))
            .AddPolicy(SecurityConstants.Policies.McpAccess, policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(ctx =>
                    HasScope(ctx.User, SecurityConstants.Scopes.McpAccess)))
            .AddPolicy(SecurityConstants.Policies.WorkspaceAdmin, policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(ctx =>
                    HasWorkspaceRole(ctx.User, SecurityConstants.WorkspaceRoles.Owner)));

        return services;
    }

    public static IApplicationBuilder UseWorkspaceIsolation(this IApplicationBuilder app) =>
        app.UseMiddleware<WorkspaceIsolationMiddleware>();

    public static bool HasScope(ClaimsPrincipal user, string requiredScope)
    {
        foreach (var claim in user.Claims)
        {
            if (claim.Type is SecurityConstants.ScopeClaim or SecurityConstants.AltScopeClaim)
            {
                var scopes = claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (scopes.Contains(requiredScope, StringComparer.Ordinal))
                    return true;
            }
        }

        return false;
    }

    public static bool HasWorkspaceRole(ClaimsPrincipal user, params string[] allowedRoles)
    {
        var role = user.FindFirst(SecurityConstants.WorkspaceRoleClaim)?.Value
            ?? user.FindFirst("role")?.Value
            ?? user.FindFirst(ClaimTypes.Role)?.Value;

        return role is not null && allowedRoles.Contains(role, StringComparer.OrdinalIgnoreCase);
    }
}

public sealed class WorkspaceIsolationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var workspaceClaim = context.User.FindFirst(SecurityConstants.WorkspaceClaim)?.Value;
            if (!Guid.TryParse(workspaceClaim, out var tokenWorkspaceId))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "missing_workspace_claim",
                    message = "Access token does not contain a valid workspace_id claim."
                });
                return;
            }

            if (context.Request.Headers.TryGetValue(SecurityConstants.WorkspaceHeader, out var headerValues))
            {
                var headerValue = headerValues.FirstOrDefault();
                if (!Guid.TryParse(headerValue, out var requestedWorkspaceId) || requestedWorkspaceId != tokenWorkspaceId)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "workspace_access_denied",
                        message = "Requested workspace does not match the authorized token workspace."
                    });
                    return;
                }
            }

            var accessor = context.RequestServices.GetService<WorkspaceContextAccessor>();
            if (accessor is not null)
            {
                var userId = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                var role = context.User.FindFirst(SecurityConstants.WorkspaceRoleClaim)?.Value;
                accessor.Current = new WorkspaceContext(tokenWorkspaceId, userId, role);
            }
        }

        await next(context);
    }
}

internal sealed class InternalOidcBackchannelHandler(Uri publicIssuer, Uri internalAuthority)
    : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not null
            && string.Equals(request.RequestUri.Host, publicIssuer.Host, StringComparison.OrdinalIgnoreCase)
            && request.RequestUri.Port == publicIssuer.Port)
        {
            var builder = new UriBuilder(request.RequestUri)
            {
                Scheme = internalAuthority.Scheme,
                Host = internalAuthority.Host,
                Port = internalAuthority.Port
            };
            request.RequestUri = builder.Uri;
        }

        return base.SendAsync(request, cancellationToken);
    }
}
