using Hermes.Contracts;
using Hermes.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hermes.Realtime;

internal sealed class SignalRRealtimeEventPublisher(IHubContext<HermesHub> hubContext) : IRealtimeEventPublisher
{
    public Task PublishToWorkspaceAsync(Guid workspaceId, string eventType, object? payload, CancellationToken ct = default)
    {
        var message = new RealtimeEventMessage(eventType, workspaceId, DateTimeOffset.UtcNow, payload);
        return hubContext.Clients.Group(workspaceId.ToString()).SendAsync("PlatformEvent", message, ct);
    }
}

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

        services.AddSingleton<IRealtimeEventPublisher, SignalRRealtimeEventPublisher>();
        return services;
    }

    public static IEndpointRouteBuilder MapRealtimeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHub<HermesHub>("/hubs/hermes")
            .RequireAuthorization(SecurityConstants.Policies.AuthenticatedUser);

        endpoints.MapPost("/api/platform/realtime/publish", async (
            PublishRealtimeEventRequest request,
            IWorkspaceContextAccessor workspace,
            IRealtimeEventPublisher publisher,
            CancellationToken ct) =>
        {
            if (workspace.Current is null || workspace.Current.WorkspaceId != request.WorkspaceId)
                return Results.Forbid();

            await publisher.PublishToWorkspaceAsync(request.WorkspaceId, request.EventType, request.Payload, ct);
            return Results.Accepted();
        }).RequireAuthorization(SecurityConstants.Policies.AuthenticatedUser);

        return endpoints;
    }
}
