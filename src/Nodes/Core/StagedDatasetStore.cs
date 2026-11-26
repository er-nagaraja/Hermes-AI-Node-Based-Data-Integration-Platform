using System.Text.Json;
using Hermes.Contracts;

namespace Hermes.Nodes.Core;

public sealed record StagedDataset(
    IReadOnlyList<ColumnSchema> Schema,
    IReadOnlyList<Dictionary<string, object?>> Rows);

public static class StagedDatasetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    public static string ResolveSafePath(string rootPath, string relativeOrFileName)
    {
        var fullRoot = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(fullRoot);

        var cleaned = relativeOrFileName.TrimStart('/', '\\');
        var combined = Path.GetFullPath(Path.Combine(fullRoot, cleaned));
        if (!combined.StartsWith(fullRoot, StringComparison.Ordinal))
            throw new InvalidOperationException("Dataset path escapes configured storage root.");

        return combined;
    }

    public static async Task<string> WriteAsync(
        string rootPath,
        Guid runId,
        string nodeId,
        StagedDataset dataset,
        CancellationToken ct = default)
    {
        var safeNodeId = SanitizeSegment(nodeId);
        var relativeRef = $"{runId:N}/{safeNodeId}.dataset.json";
        var fullPath = ResolveSafePath(rootPath, relativeRef);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await using var stream = File.Create(fullPath);
        await JsonSerializer.SerializeAsync(stream, dataset, JsonOptions, ct);
        return relativeRef;
    }

    public static async Task<StagedDataset> ReadAsync(
        string rootPath,
        string datasetRef,
        CancellationToken ct = default)
    {
        var fullPath = ResolveSafePath(rootPath, datasetRef);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Staged dataset '{datasetRef}' was not found.", fullPath);

        await using var stream = File.OpenRead(fullPath);
        var raw = await JsonSerializer.DeserializeAsync<StagedDataset>(stream, JsonOptions, ct)
            ?? throw new InvalidDataException($"Staged dataset '{datasetRef}' is empty.");

        var normalizedRows = raw.Rows
            .Select(row => row.ToDictionary(
                kv => kv.Key,
                kv => UnwrapJsonValue(kv.Value),
                StringComparer.OrdinalIgnoreCase))
            .ToList();

        return new StagedDataset(raw.Schema, normalizedRows);
    }

    public static object? UnwrapJsonValue(object? value)
    {
        if (value is not JsonElement je)
            return value;

        return je.ValueKind switch
        {
            JsonValueKind.String => je.GetString(),
            JsonValueKind.Number => je.TryGetInt64(out var l) ? l : je.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => je.GetRawText()
        };
    }

    private static string SanitizeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}
