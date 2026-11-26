using Hermes.Nodes.Core;

namespace Hermes.Nodes.SQLite;

public sealed class SqliteSourceNode : IWorkflowNode
{
    public string Type => "source.sqlite";

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct)
    {
        if (!context.Configuration.TryGetValue("snapshotPath", out var path) || string.IsNullOrWhiteSpace(path?.ToString()))
            return Task.FromResult(ValidationResult.Failure("SQLite snapshotPath is required."));

        return Task.FromResult(ValidationResult.Success());
    }

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "SQLite extraction stub"));
}
