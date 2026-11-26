using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.RegularExpressions;

namespace Hermes.Observability;

public static class HermesTelemetry
{
    public static readonly ActivitySource Source = new(TelemetryConstants.ActivitySourceName);
    public static readonly Meter Meter = new(TelemetryConstants.MeterName);

    public static readonly Counter<long> AiRequestsCounter =
        Meter.CreateCounter<long>("hermes.ai.requests", description: "Number of LLM requests");

    public static readonly Histogram<double> AiDurationMs =
        Meter.CreateHistogram<double>("hermes.ai.duration_ms", unit: "ms", description: "LLM request latency in milliseconds");

    public static readonly Counter<long> AiInputTokensCounter =
        Meter.CreateCounter<long>("hermes.ai.tokens.input", description: "Reported input tokens");

    public static readonly Counter<long> AiOutputTokensCounter =
        Meter.CreateCounter<long>("hermes.ai.tokens.output", description: "Reported output tokens");

    public static readonly Counter<long> ToolCallsCounter =
        Meter.CreateCounter<long>("hermes.tools.calls", description: "Number of agent and MCP tool invocations");

    public static readonly Counter<long> ProposalDecisionsCounter =
        Meter.CreateCounter<long>("hermes.proposals.decisions", description: "Pipeline patch proposal approvals and rejections");

    public static readonly Histogram<double> NodeDurationMs =
        Meter.CreateHistogram<double>("hermes.node.duration_ms", unit: "ms", description: "Pipeline node activity duration in milliseconds");

    public static readonly Counter<long> NodeRowsCounter =
        Meter.CreateCounter<long>("hermes.node.rows", description: "Rows processed by pipeline node activities");

    public static readonly Counter<long> NodeFailuresCounter =
        Meter.CreateCounter<long>("hermes.node.failures", description: "Failed pipeline node activities");

    public static async Task<TResult> TraceNodeAsync<TResult>(
        string nodeType,
        string nodeId,
        Guid runId,
        Guid workspaceId,
        Func<Task<TResult>> action,
        Func<TResult, long> rowsSelector)
    {
        using var activity = Source.StartActivity($"node.execute.{nodeType}");
        activity?.SetTag("node.type", nodeType);
        activity?.SetTag("node.id", nodeId);
        activity?.SetTag("run.id", runId.ToString());
        activity?.SetTag("workspace.id", workspaceId.ToString());

        var sw = Stopwatch.StartNew();
        try
        {
            var result = await action();
            sw.Stop();

            var rows = rowsSelector(result);
            activity?.SetTag("node.rows_processed", rows);
            NodeDurationMs.Record(sw.Elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("node_type", nodeType));
            if (rows > 0)
                NodeRowsCounter.Add(rows, new KeyValuePair<string, object?>("node_type", nodeType));

            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            activity?.SetStatus(ActivityStatusCode.Error, RedactionHelper.RedactText(ex.Message));
            NodeFailuresCounter.Add(1, new KeyValuePair<string, object?>("node_type", nodeType));
            throw;
        }
    }
}

public static partial class RedactionHelper
{
    private static readonly string[] SensitiveKeyFragments =
    [
        "token", "secret", "password", "pwd", "apikey", "api_key", "authorization",
        "connectionstring", "email", "first_name", "last_name", "full_name",
        "prompt", "content", "sql", "rulesjson"
    ];

    public static string RedactText(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var redacted = BearerRegex().Replace(value, $"Bearer {TelemetryConstants.RedactedValue}");
        redacted = DatabricksPatRegex().Replace(redacted, TelemetryConstants.RedactedValue);
        redacted = KeyValueSecretRegex().Replace(redacted, $"$1={TelemetryConstants.RedactedValue}");
        return redacted;
    }

    public static Dictionary<string, object?> RedactDictionary(IReadOnlyDictionary<string, object?>? source)
    {
        if (source is null)
            return [];

        var result = new Dictionary<string, object?>(source.Count, StringComparer.Ordinal);
        foreach (var kv in source)
        {
            var isSensitive = SensitiveKeyFragments.Any(fragment =>
                kv.Key.Contains(fragment, StringComparison.OrdinalIgnoreCase));

            result[kv.Key] = isSensitive
                ? TelemetryConstants.RedactedValue
                : kv.Value is string str
                    ? RedactText(str)
                    : kv.Value;
        }

        return result;
    }

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"\bdapi[a-f0-9]{16,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex DatabricksPatRegex();

    [GeneratedRegex(@"(?i)\b(password|pwd|token|secret|api_key|apikey)\s*[:=]\s*([^\s;,&""']+)", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValueSecretRegex();
}
