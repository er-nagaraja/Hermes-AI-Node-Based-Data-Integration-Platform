using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Core;
using Hermes.Nodes.Databricks;
using Hermes.Nodes.End;
using Hermes.Nodes.SQLite;
using Hermes.Nodes.Start;
using Hermes.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Hermes.Pipeline;

public static class PipelineModuleExtensions
{
    public static IServiceCollection AddPipelineModule(this IServiceCollection services)
    {
        services.AddSingleton<IWorkflowNode, TriggerManualNode>();
        services.AddSingleton<IWorkflowNode, SqliteSourceNode>();
        services.AddSingleton<IWorkflowNode, BusinessLogicTransformNode>();
        services.AddSingleton<IWorkflowNode, DatabricksDestinationNode>();
        services.AddSingleton<IWorkflowNode, ActionEndNode>();
        return services;
    }

    public static IEndpointRouteBuilder MapPipelineEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/platform/nodes", (IEnumerable<IWorkflowNode> nodes) =>
            Results.Ok(nodes.Select(n => new { n.Type })))
            .RequireAuthorization(SecurityConstants.Policies.PipelineRead);

        endpoints.MapGet("/api/platform/me", (IWorkspaceContextAccessor workspace) =>
            Results.Ok(workspace.Current))
            .RequireAuthorization(SecurityConstants.Policies.AuthenticatedUser);

        return endpoints;
    }
}
