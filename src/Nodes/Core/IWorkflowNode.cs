namespace Hermes.Nodes.Core;

public sealed record NodeContext(
    Guid RunId,
    Guid WorkspaceId,
    string NodeId,
    IReadOnlyDictionary<string, object?> Configuration,
    string? InputDatasetRef = null,
    string? DatasetRootPath = null);

public sealed record ValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static ValidationResult Success() => new(true, Array.Empty<string>());
    public static ValidationResult Failure(params string[] errors) => new(false, errors);
}

public sealed record ColumnSchema(string Name, string DataType, bool Nullable = true);

public sealed record NodePreview(
    IReadOnlyList<ColumnSchema> Schema,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> SampleRows);

public sealed record NodeResult(
    bool Succeeded,
    long RowsProcessed,
    string? OutputDatasetRef = null,
    string? Summary = null);

public interface IWorkflowNode
{
    string Type { get; }
    Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct);
    Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct);
    Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct);
}
