using Hermes.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Hermes.Execution;

public static class ExecutionModuleExtensions
{
    public static IServiceCollection AddExecutionModule(this IServiceCollection services) => services;

    public static IEndpointRouteBuilder MapExecutionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/platform/executions/status", () =>
            Results.Ok(new { service = "Hermes.Execution", status = "ready" }))
            .RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        return endpoints;
    }
}
