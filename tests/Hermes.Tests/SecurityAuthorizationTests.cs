using System.Security.Claims;
using Hermes.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hermes.Tests;

public sealed class SecurityAuthorizationTests
{
    [Fact]
    public async Task WorkspaceIsolation_MatchingHeader_AllowsAndPopulatesContext()
    {
        var workspaceId = Guid.NewGuid();
        var services = new ServiceCollection()
            .AddHermesAuthorizationPolicies()
            .BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", "user-1"),
                new Claim(SecurityConstants.WorkspaceClaim, workspaceId.ToString()),
                new Claim(SecurityConstants.WorkspaceRoleClaim, SecurityConstants.WorkspaceRoles.Owner)
            ], "Bearer"))
        };
        httpContext.Request.Headers[SecurityConstants.WorkspaceHeader] = workspaceId.ToString();

        var calledNext = false;
        var middleware = new WorkspaceIsolationMiddleware(_ =>
        {
            calledNext = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext);

        Assert.True(calledNext);
        Assert.Equal(StatusCodes.Status200OK, httpContext.Response.StatusCode);
    }

    [Fact]
    public async Task WorkspaceIsolation_CrossWorkspaceHeader_ReturnsForbidden()
    {
        var tokenWorkspace = Guid.NewGuid();
        var otherWorkspace = Guid.NewGuid();
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", "user-1"),
                new Claim(SecurityConstants.WorkspaceClaim, tokenWorkspace.ToString())
            ], "Bearer"))
        };
        httpContext.Request.Headers[SecurityConstants.WorkspaceHeader] = otherWorkspace.ToString();

        var calledNext = false;
        var middleware = new WorkspaceIsolationMiddleware(_ =>
        {
            calledNext = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext);

        Assert.False(calledNext);
        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
    }

    [Fact]
    public async Task WorkspaceIsolation_MissingWorkspaceClaim_ReturnsForbidden()
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", "user-1")
            ], "Bearer"))
        };

        var calledNext = false;
        var middleware = new WorkspaceIsolationMiddleware(_ =>
        {
            calledNext = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext);

        Assert.False(calledNext);
        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
    }

    [Fact]
    public void ScopeAndRoleHelpers_EnforceLeastPrivilege()
    {
        var viewer = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(SecurityConstants.ScopeClaim, "openid profile pipeline:read agent:chat"),
            new Claim(SecurityConstants.WorkspaceRoleClaim, SecurityConstants.WorkspaceRoles.Viewer)
        ], "Bearer"));

        Assert.True(HermesSecurityExtensions.HasScope(viewer, SecurityConstants.Scopes.PipelineRead));
        Assert.False(HermesSecurityExtensions.HasScope(viewer, SecurityConstants.Scopes.PipelineWrite));
        Assert.False(HermesSecurityExtensions.HasWorkspaceRole(viewer, SecurityConstants.WorkspaceRoles.Owner, SecurityConstants.WorkspaceRoles.Editor));
    }
}
