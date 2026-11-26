using Hermes.Nodes.Core;
using Hermes.Nodes.SQLite;
using Hermes.Observability;
using Microsoft.Extensions.Configuration;
using Temporalio.Activities;

namespace Hermes.Workers.Source;

public sealed class SourceActivities(SqliteSourceNode node, IConfiguration configuration)
{
    [Activity]
    public Task<NodeResult> ExtractSqliteAsync(NodeContext context)
    {
        ActivityExecutionContext.Current.Heartbeat("Extracting SQLite snapshot");
        var root = configuration["DatasetStorage:RootPath"] ?? context.DatasetRootPath;
        var scopedContext = context with { DatasetRootPath = root };
        return HermesTelemetry.TraceNodeAsync(
            node.Type,
            scopedContext.NodeId,
            scopedContext.RunId,
            scopedContext.WorkspaceId,
            () => node.ExecuteAsync(scopedContext, ActivityExecutionContext.Current.CancellationToken),
            r => r.RowsProcessed);
    }
}
