using Hermes.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hermes.Realtime;

public sealed class HermesHub : Hub
{
    public Task JoinWorkspace(string workspaceId)
    {
        var tokenWorkspace = Context.User?.FindFirst(SecurityConstants.WorkspaceClaim)?.Value;
        if (!string.Equals(tokenWorkspace, workspaceId, StringComparison.OrdinalIgnoreCase))
            throw new HubException("Workspace access denied.");

        return Groups.AddToGroupAsync(Context.ConnectionId, workspaceId);
    }
}

public static class RealtimeModuleExtensions
{
    public static IServiceCollection AddRealtimeModule(this IServiceCollection services, IConfiguration configuration)
    {
        var signalR = services.AddSignalR();
        var redisConnection = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnection))
        {
            signalR.AddStackExchangeRedis(redisConnection);
        }

        return services;
    }

    public static IEndpointRouteBuilder MapRealtimeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHub<HermesHub>("/hubs/hermes")
            .RequireAuthorization(SecurityConstants.Policies.AuthenticatedUser);

        return endpoints;
    }
}
