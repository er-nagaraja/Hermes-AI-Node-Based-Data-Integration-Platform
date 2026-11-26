using System.Net;
using Hermes.Contracts;
using Hermes.Mcp;
using Hermes.Observability;
using Hermes.Security;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hermes.Tests;

public sealed class Phase5ObservabilityAndMcpTests
{
    [Fact]
    public void RedactionHelper_MasksTokensPasswordsAndCustomerFields()
    {
        var raw = "Authorization: Bearer abc123.def456 dapi0123456789abcdef0123 password=SuperSecret123";
        var redacted = RedactionHelper.RedactText(raw);

        Assert.DoesNotContain("abc123.def456", redacted);
        Assert.DoesNotContain("dapi0123456789abcdef0123", redacted);
        Assert.DoesNotContain("SuperSecret123", redacted);
        Assert.Contains(TelemetryConstants.RedactedValue, redacted);

        var dict = RedactionHelper.RedactDictionary(new Dictionary<string, object?>
        {
            ["pipelineId"] = "p-1",
            ["email"] = "ada@example.com",
            ["first_name"] = "Ada",
            ["databricksToken"] = "dapi_secret",
            ["rowsProcessed"] = 8
        });

        Assert.Equal("p-1", dict["pipelineId"]);
        Assert.Equal(8, dict["rowsProcessed"]);
        Assert.Equal(TelemetryConstants.RedactedValue, dict["email"]);
        Assert.Equal(TelemetryConstants.RedactedValue, dict["first_name"]);
        Assert.Equal(TelemetryConstants.RedactedValue, dict["databricksToken"]);
    }

    [Fact]
    public async Task McpTools_DiscoverNodesAndRedactsErrors()
    {
        var tools = new HermesMcpTools(new FakePlatformGateway(), new FakeWorkspaceAccessor());

        var nodesJson = await tools.DiscoverNodesAsync(TestContext.Current.CancellationToken);
        Assert.Contains("source.sqlite", nodesJson);

        var errJson = await tools.RequestExecutionAsync(Guid.NewGuid(), ct: TestContext.Current.CancellationToken);
        Assert.DoesNotContain("dapi0123456789abcdef0123", errJson);
        Assert.Contains(TelemetryConstants.RedactedValue, errJson);
    }

    private sealed class FakeWorkspaceAccessor : IWorkspaceContextAccessor
    {
        public WorkspaceContext? Current { get; } = new(Guid.NewGuid(), "test-user", SecurityConstants.WorkspaceRoles.Owner);
    }

    private sealed class FakePlatformGateway : IPlatformGateway
    {
        public Task<IReadOnlyList<NodeDefinition>> ListNodesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<NodeDefinition>>([
                new NodeDefinition("source.sqlite", "1.0.0", "SQLite Source", "Source", "Reads SQLite", "source-workers", [], [], ["execute"], "{}", [])
            ]);

        public Task<IReadOnlyList<PipelineSummaryDto>> ListPipelinesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PipelineSummaryDto>>([]);

        public Task<PipelineVersionDto?> GetPipelineAsync(Guid pipelineId, CancellationToken ct = default) =>
            Task.FromResult<PipelineVersionDto?>(null);

        public Task<PipelineVersionDto> CreatePipelineAsync(CreatePipelineRequest payload, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<(HttpStatusCode StatusCode, PipelineVersionDto? Pipeline, string? ErrorBody)> UpdatePipelineAsync(Guid pipelineId, UpdatePipelineRequest payload, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<PipelineValidationResponse> ValidatePipelineAsync(PipelineGraph graph, CancellationToken ct = default) =>
            Task.FromResult(new PipelineValidationResponse(true, [], []));

        public Task<NodePreview> PreviewNodeAsync(NodePreviewRequest payload, CancellationToken ct = default) =>
            Task.FromResult(new NodePreview([], []));

        public Task<PipelineRunDto?> ExecutePipelineAsync(Guid pipelineId, int? version, CancellationToken ct = default) =>
            throw new InvalidOperationException("Failed with token dapi0123456789abcdef0123");

        public Task<PipelineRunDto?> CancelExecutionAsync(Guid runId, CancellationToken ct = default) =>
            Task.FromResult<PipelineRunDto?>(null);

        public Task<PipelineRunDto?> GetExecutionStatusAsync(Guid runId, CancellationToken ct = default) =>
            Task.FromResult<PipelineRunDto?>(null);

        public Task PublishRealtimeAsync(Guid workspaceId, string eventType, object? payload, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
