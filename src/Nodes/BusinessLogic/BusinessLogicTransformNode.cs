using Hermes.Nodes.Core;

namespace Hermes.Nodes.BusinessLogic;

public sealed class BusinessLogicTransformNode : IWorkflowNode
{
    public string Type => "transform.business_logic";

    public Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(ValidationResult.Success());

    public Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodePreview([], []));

    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct) =>
        Task.FromResult(new NodeResult(true, 0, Summary: "Business logic transform stub"));
}
