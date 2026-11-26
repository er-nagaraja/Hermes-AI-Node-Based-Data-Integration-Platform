using Hermes.Nodes.Core;

namespace Hermes.Nodes.Databricks;

public sealed class DatabricksDestinationNode : IWorkflowNode
{
    public string Type => "destination.databricks";

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct)
    {
        if (!context.Configuration.TryGetValue("table", out var table) || string.IsNullOrWhiteSpace(table?.ToString()))
            return Task.FromResult(ValidationResult.Failure("Databricks target table is required."));

        return Task.FromResult(ValidationResult.Success());
    }

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "Databricks load stub"));
}
