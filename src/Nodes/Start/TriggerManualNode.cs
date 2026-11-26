using Hermes.Nodes.Core;

namespace Hermes.Nodes.Start;

public sealed class TriggerManualNode : IWorkflowNode
{
    public string Type => "trigger.manual";

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(ValidationResult.Success());

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "Manual trigger started"));
}
