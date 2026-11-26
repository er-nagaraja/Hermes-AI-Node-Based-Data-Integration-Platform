using Hermes.Nodes.Core;

namespace Hermes.Nodes.End;

public sealed class ActionEndNode : IWorkflowNode
{
    public string Type => "action.end";

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(ValidationResult.Success());

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "Pipeline execution completed"));
}
