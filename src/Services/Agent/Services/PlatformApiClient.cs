using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Hermes.Contracts;
using Hermes.Security;

namespace Hermes.Agent.Services;

public sealed class PlatformApiClient(HttpClient http, IHttpContextAccessor httpContextAccessor) : IPlatformGateway
{
    public async Task<IReadOnlyList<NodeDefinition>> ListNodesAsync(CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, "/api/platform/nodes");
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<List<NodeDefinition>>(ct) ?? [];
    }

    public async Task<IReadOnlyList<PipelineSummaryDto>> ListPipelinesAsync(CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, "/api/platform/pipelines");
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<List<PipelineSummaryDto>>(ct) ?? [];
    }

    public async Task<PipelineVersionDto?> GetPipelineAsync(Guid pipelineId, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, $"/api/platform/pipelines/{pipelineId}");
        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.NotFound)
            return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<PipelineVersionDto>(ct);
    }

    public async Task<PipelineVersionDto> CreatePipelineAsync(CreatePipelineRequest payload, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, "/api/platform/pipelines");
        req.Content = JsonContent.Create(payload);
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<PipelineVersionDto>(ct))!;
    }

    public async Task<(HttpStatusCode StatusCode, PipelineVersionDto? Pipeline, string? ErrorBody)> UpdatePipelineAsync(
        Guid pipelineId,
        UpdatePipelineRequest payload,
        CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Put, $"/api/platform/pipelines/{pipelineId}");
        req.Content = JsonContent.Create(payload);
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            return (res.StatusCode, null, await res.Content.ReadAsStringAsync(ct));

        var dto = await res.Content.ReadFromJsonAsync<PipelineVersionDto>(ct);
        return (res.StatusCode, dto, null);
    }

    public async Task<PipelineValidationResponse> ValidatePipelineAsync(PipelineGraph graph, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, "/api/platform/pipelines/validate");
        req.Content = JsonContent.Create(graph);
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<PipelineValidationResponse>(ct)
            ?? new PipelineValidationResponse(false, ["Empty validation response."], []);
    }

    public async Task<NodePreview> PreviewNodeAsync(NodePreviewRequest payload, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, "/api/platform/nodes/preview");
        req.Content = JsonContent.Create(payload);
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<NodePreview>(ct) ?? new NodePreview([], []);
    }

    public async Task<PipelineRunDto?> ExecutePipelineAsync(Guid pipelineId, int? version, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, $"/api/platform/pipelines/{pipelineId}/execute");
        req.Content = JsonContent.Create(new ExecutePipelineRequest(version));
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<PipelineRunDto>(ct);
    }

    public async Task<PipelineRunDto?> CancelExecutionAsync(Guid runId, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, $"/api/platform/executions/{runId}/cancel");
        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.NotFound)
            return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<PipelineRunDto>(ct);
    }

    public async Task<PipelineRunDto?> GetExecutionStatusAsync(Guid runId, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, $"/api/platform/executions/{runId}");
        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.NotFound)
            return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<PipelineRunDto>(ct);
    }

    public async Task PublishRealtimeAsync(Guid workspaceId, string eventType, object? payload, CancellationToken ct = default)
    {
        try
        {
            using var req = CreateRequest(HttpMethod.Post, "/api/platform/realtime/publish");
            req.Content = JsonContent.Create(new PublishRealtimeEventRequest(workspaceId, eventType, payload));
            using var _ = await http.SendAsync(req, ct);
        }
        catch
        {
            // Realtime broadcast should not fail the primary API response if hub relay is unavailable.
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativeUri)
    {
        var req = new HttpRequestMessage(method, relativeUri);
        var ctx = httpContextAccessor.HttpContext;
        if (ctx is not null)
        {
            if (ctx.Request.Headers.TryGetValue("Authorization", out var auth)
                && AuthenticationHeaderValue.TryParse(auth.FirstOrDefault(), out var headerVal))
            {
                req.Headers.Authorization = headerVal;
            }

            if (ctx.Request.Headers.TryGetValue(SecurityConstants.WorkspaceHeader, out var wsHeader))
            {
                req.Headers.TryAddWithoutValidation(SecurityConstants.WorkspaceHeader, wsHeader.ToArray());
            }
        }
        return req;
    }
}
