using System.Text.Json;
using Hermes.Contracts;
using NJsonSchema;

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
    NodeDefinition Descriptor { get; }
    Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct);
    Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct);
    Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct);
}

public static class NodeSchemaHelper
{
    public static string GenerateJsonSchema<TConfig>() =>
        JsonSchema.FromType<TConfig>().ToJson();

    public static string? GetString(IReadOnlyDictionary<string, object?> config, string key)
    {
        if (!config.TryGetValue(key, out var raw) || raw is null)
            return null;

        if (raw is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.String => je.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => je.ToString()
            };
        }

        return raw.ToString();
    }

    public static int? GetInt(IReadOnlyDictionary<string, object?> config, string key)
    {
        var str = GetString(config, key);
        return int.TryParse(str, out var value) ? value : null;
    }
}
