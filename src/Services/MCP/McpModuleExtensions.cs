using Hermes.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Hermes.Mcp;

public static class McpModuleExtensions
{
    public static IServiceCollection AddHermesMcpModule(this IServiceCollection services)
    {
        services.AddMcpServer()
            .WithHttpTransport()
            .WithTools<HermesMcpTools>();
        return services;
    }

    public static IEndpointRouteBuilder MapHermesMcpEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMcp("/mcp")
            .RequireAuthorization(SecurityConstants.Policies.McpAccess);

        endpoints.MapGet("/mcp/status", () => Results.Ok(new { service = "Hermes.Mcp", status = "ready" }))
            .RequireAuthorization(SecurityConstants.Policies.McpAccess);

        return endpoints;
    }
}
