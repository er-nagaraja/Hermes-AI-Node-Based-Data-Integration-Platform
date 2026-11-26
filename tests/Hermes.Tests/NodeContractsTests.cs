using Hermes.Nodes.Core;
using Hermes.Nodes.Databricks;
using Hermes.Nodes.SQLite;
using Hermes.Nodes.Start;
using Xunit;

namespace Hermes.Tests;

public sealed class NodeContractsTests
{
    [Fact]
    public async Task TriggerManualNode_Validate_ReturnsSuccess()
    {
        var node = new TriggerManualNode();
        var context = new NodeContext(Guid.NewGuid(), Guid.NewGuid(), "start-1", new Dictionary<string, object?>());

        var result = await node.ValidateAsync(context, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Equal("trigger.manual", node.Type);
    }

    [Fact]
    public async Task SqliteSourceNode_WithoutSnapshotPath_FailsValidation()
    {
        var node = new SqliteSourceNode();
        var context = new NodeContext(Guid.NewGuid(), Guid.NewGuid(), "sqlite-1", new Dictionary<string, object?>());

        var result = await node.ValidateAsync(context, CancellationToken.None);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task DatabricksDestinationNode_WithoutTable_FailsValidation()
    {
        var node = new DatabricksDestinationNode();
        var context = new NodeContext(Guid.NewGuid(), Guid.NewGuid(), "dbx-1", new Dictionary<string, object?>());

        var result = await node.ValidateAsync(context, CancellationToken.None);

        Assert.False(result.IsValid);
    }
}
