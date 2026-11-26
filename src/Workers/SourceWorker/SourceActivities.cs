using Hermes.Nodes.Core;
using Hermes.Nodes.SQLite;
using Temporalio.Activities;

namespace Hermes.Workers.Source;

public sealed class SourceActivities(SqliteSourceNode node)
{
    [Activity]
    public Task<NodeResult> ExtractSqliteAsync(NodeContext context, CancellationToken ct) =>
        node.ExecuteAsync(context, ct);
}
