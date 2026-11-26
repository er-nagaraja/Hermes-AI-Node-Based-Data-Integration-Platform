using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Hermes.Agent.Data;
using Hermes.Agent.Tools;
using Hermes.Contracts;
using Hermes.Messaging;
using Hermes.Observability;
using Hermes.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Hermes.Agent.Endpoints;

public static class AgentEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const string SystemPrompt = """
        You are Hermes, an AI data integration assistant for the Hermes AI platform.
        You help users inspect, configure, validate, and modify data pipelines using the provided structured tools.
        Rules:
        1. Always inspect the pipeline (`get_pipeline`, `get_ui_context`) and node schemas (`list_node_types`, `get_node_schema`) when you need node IDs, types, or fields.
        2. For `transform.business_logic` nodes, rules live in the `rulesJson` config field as a JSON array string of declarative ops (`rename`, `combine`, `lowercase`, `uppercase`, `trim`, `filter_not_empty`, `filter`, `cast_timestamp`, `derive`, `drop`).
        3. Pipeline changes must be proposed via `update_node`, `add_node`, `remove_node`, `connect_nodes`, or `propose_patch` so the user can review and approve them.
        4. Keep responses concise and explain clearly what patch was proposed or what error occurred.
        """;

    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/agent/chat", async (
            AgentChatRequest request,
            IWorkspaceContextAccessor workspace,
            AgentDbContext db,
            IPlatformGateway platform,
            IChatClient chatClient,
            IConfiguration configuration,
            IEventBus eventBus,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var userId = workspace.Current.UserId ?? "unknown";

            ChatSessionEntity? session = null;
            if (request.SessionId is Guid sid && sid != Guid.Empty)
            {
                session = await db.ChatSessions
                    .FirstOrDefaultAsync(s => s.Id == sid && s.WorkspaceId == workspaceId, ct);
            }

            if (session is null)
            {
                session = new ChatSessionEntity
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = workspaceId,
                    PipelineId = request.UiContext?.PipelineId,
                    UserId = userId,
                    Title = request.Message.Length > 60 ? request.Message[..60] : request.Message
                };
                db.ChatSessions.Add(session);
                await db.SaveChangesAsync(ct);
            }

            var userMsg = new ChatMessageEntity
            {
                Id = Guid.NewGuid(),
                SessionId = session.Id,
                WorkspaceId = workspaceId,
                Role = "user",
                Content = request.Message
            };
            db.ChatMessages.Add(userMsg);
            await db.SaveChangesAsync(ct);

            var history = await db.ChatMessages
                .Where(m => m.SessionId == session.Id)
                .OrderBy(m => m.CreatedAtUtc)
                .Take(20)
                .ToListAsync(ct);

            var messages = new List<ChatMessage> { new(ChatRole.System, SystemPrompt) };
            if (request.UiContext is not null)
            {
                messages.Add(new ChatMessage(ChatRole.System, $"Current UI Context: {JsonSerializer.Serialize(request.UiContext, JsonOptions)}"));
            }

            foreach (var h in history)
            {
                var role = h.Role == "assistant" ? ChatRole.Assistant : ChatRole.User;
                messages.Add(new ChatMessage(role, h.Content));
            }

            var toolSession = new HermesAgentToolSession(session.Id, workspaceId, userId, request.UiContext, platform, db);
            var options = new ChatOptions { Tools = toolSession.BuildTools() };
            var llmProvider = configuration["LLM:Provider"] ?? "openai-compatible";
            var llmModel = configuration["LLM:ModelId"] ?? "docker.io/ai/gemma4:e2b-q4_K_M";

            using var aiActivity = HermesTelemetry.Source.StartActivity("agent.chat");
            aiActivity?.SetTag("workspace.id", workspaceId.ToString());
            aiActivity?.SetTag("llm.provider", llmProvider);
            aiActivity?.SetTag("llm.model", llmModel);

            var sw = Stopwatch.StartNew();
            string replyText;
            try
            {
                var response = await chatClient.GetResponseAsync(messages, options, ct);
                sw.Stop();

                var inputTokens = response.Usage?.InputTokenCount ?? 0;
                var outputTokens = response.Usage?.OutputTokenCount ?? 0;
                aiActivity?.SetTag("ai.latency_ms", sw.Elapsed.TotalMilliseconds);
                aiActivity?.SetTag("ai.tokens.input", inputTokens);
                aiActivity?.SetTag("ai.tokens.output", outputTokens);

                HermesTelemetry.AiRequestsCounter.Add(1,
                    new KeyValuePair<string, object?>("provider", llmProvider),
                    new KeyValuePair<string, object?>("model", llmModel),
                    new KeyValuePair<string, object?>("outcome", "success"));
                HermesTelemetry.AiDurationMs.Record(sw.Elapsed.TotalMilliseconds,
                    new KeyValuePair<string, object?>("provider", llmProvider),
                    new KeyValuePair<string, object?>("model", llmModel));
                if (inputTokens > 0)
                    HermesTelemetry.AiInputTokensCounter.Add(inputTokens, new KeyValuePair<string, object?>("model", llmModel));
                if (outputTokens > 0)
                    HermesTelemetry.AiOutputTokensCounter.Add(outputTokens, new KeyValuePair<string, object?>("model", llmModel));

                replyText = string.IsNullOrWhiteSpace(response.Text)
                    ? "Completed tool check."
                    : response.Text.Trim();
            }
            catch (Exception ex)
            {
                sw.Stop();
                var redactedErr = RedactionHelper.RedactText(ex.Message);
                aiActivity?.SetStatus(ActivityStatusCode.Error, redactedErr);
                HermesTelemetry.AiRequestsCounter.Add(1,
                    new KeyValuePair<string, object?>("provider", llmProvider),
                    new KeyValuePair<string, object?>("model", llmModel),
                    new KeyValuePair<string, object?>("outcome", "error"));
                replyText = $"LLM call failed ({redactedErr}). Ensure Docker Model Runner / local LLM endpoint is reachable.";
            }

            var assistantMsg = new ChatMessageEntity
            {
                Id = Guid.NewGuid(),
                SessionId = session.Id,
                WorkspaceId = workspaceId,
                Role = "assistant",
                Content = replyText
            };
            db.ChatMessages.Add(assistantMsg);
            session.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            await platform.PublishRealtimeAsync(workspaceId, PlatformEvents.ChatMessage, new
            {
                sessionId = session.Id,
                role = "assistant",
                content = replyText
            }, ct);
            await eventBus.PublishAsync(new EventEnvelope<object>(Guid.NewGuid(), session.Id, workspaceId, PlatformEvents.ChatMessage, DateTimeOffset.UtcNow, new { sessionId = session.Id }), ct);

            return Results.Ok(new AgentChatResponse(session.Id, replyText, toolSession.CreatedProposals));
        }).RequireAuthorization(SecurityConstants.Policies.AgentChat);

        endpoints.MapGet("/api/agent/sessions/{sessionId:guid}/messages", async (
            Guid sessionId,
            IWorkspaceContextAccessor workspace,
            AgentDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var messages = await db.ChatMessages
                .Where(m => m.SessionId == sessionId && m.WorkspaceId == workspaceId)
                .OrderBy(m => m.CreatedAtUtc)
                .Select(m => new AgentChatMessageDto(m.Id, m.Role, m.Content, m.CreatedAtUtc))
                .ToListAsync(ct);

            return Results.Ok(messages);
        }).RequireAuthorization(SecurityConstants.Policies.AgentChat);

        endpoints.MapGet("/api/agent/proposals", async (
            Guid? pipelineId,
            IWorkspaceContextAccessor workspace,
            AgentDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var query = db.PatchProposals.Where(p => p.WorkspaceId == workspaceId);
            if (pipelineId is Guid pid)
                query = query.Where(p => p.PipelineId == pid);

            var rows = await query
                .OrderByDescending(p => p.CreatedAtUtc)
                .Take(20)
                .ToListAsync(ct);

            return Results.Ok(rows.Select(ToProposalDto));
        }).RequireAuthorization(SecurityConstants.Policies.AgentChat);

        endpoints.MapPost("/api/agent/proposals/{proposalId:guid}/approve", async (
            Guid proposalId,
            IWorkspaceContextAccessor workspace,
            AgentDbContext db,
            IPlatformGateway platform,
            IEventBus eventBus,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var userId = workspace.Current.UserId ?? "unknown";
            var proposal = await db.PatchProposals
                .FirstOrDefaultAsync(p => p.Id == proposalId && p.WorkspaceId == workspaceId, ct);

            if (proposal is null)
                return Results.NotFound();

            if (!string.Equals(proposal.RequestedBy, userId, StringComparison.Ordinal))
            {
                return Results.Forbid();
            }

            if (proposal.Status != "Pending")
            {
                return Results.Conflict(new
                {
                    error = "proposal_not_pending",
                    message = $"Proposal is already '{proposal.Status}'."
                });
            }

            var proposedGraph = JsonSerializer.Deserialize<PipelineGraph>(proposal.ProposedGraphJson, JsonOptions)!;
            var (statusCode, updatedPipeline, errorBody) = await platform.UpdatePipelineAsync(
                proposal.PipelineId,
                new UpdatePipelineRequest(proposedGraph.Name, null, proposal.BaseVersion, proposedGraph),
                ct);

            if (statusCode == HttpStatusCode.Conflict)
            {
                proposal.Status = "Stale";
                proposal.DecidedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                return Results.Conflict(new
                {
                    error = "stale_pipeline_version",
                    message = "Pipeline was modified after this patch was proposed. Please ask Hermes to generate a fresh patch."
                });
            }

            if (updatedPipeline is null)
                return Results.Problem(detail: errorBody, statusCode: (int)statusCode);

            proposal.Status = "Approved";
            proposal.ApprovedBy = userId;
            proposal.DecidedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            HermesTelemetry.ProposalDecisionsCounter.Add(1, new KeyValuePair<string, object?>("decision", "approved"));

            await platform.PublishRealtimeAsync(workspaceId, PlatformEvents.PipelinePatchApproved, new
            {
                proposalId = proposal.Id,
                pipelineId = proposal.PipelineId,
                version = updatedPipeline.Version
            }, ct);
            await eventBus.PublishAsync(new EventEnvelope<object>(Guid.NewGuid(), proposal.Id, workspaceId, PlatformEvents.PipelinePatchApproved, DateTimeOffset.UtcNow, new { proposalId = proposal.Id, updatedPipeline.Version }), ct);

            return Results.Ok(updatedPipeline);
        }).RequireAuthorization(SecurityConstants.Policies.PipelineWrite);

        endpoints.MapPost("/api/agent/proposals/{proposalId:guid}/reject", async (
            Guid proposalId,
            IWorkspaceContextAccessor workspace,
            AgentDbContext db,
            CancellationToken ct) =>
        {
            if (workspace.Current is null)
                return Results.Forbid();

            var workspaceId = workspace.Current.WorkspaceId;
            var proposal = await db.PatchProposals
                .FirstOrDefaultAsync(p => p.Id == proposalId && p.WorkspaceId == workspaceId, ct);

            if (proposal is null)
                return Results.NotFound();

            if (proposal.Status == "Pending")
            {
                proposal.Status = "Rejected";
                proposal.DecidedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                HermesTelemetry.ProposalDecisionsCounter.Add(1, new KeyValuePair<string, object?>("decision", "rejected"));
            }

            return Results.Ok(ToProposalDto(proposal));
        }).RequireAuthorization(SecurityConstants.Policies.AgentChat);

        return endpoints;
    }

    private static PipelinePatchProposalDto ToProposalDto(PipelinePatchProposalEntity e) =>
        new(
            e.Id,
            e.SessionId,
            e.PipelineId,
            e.BaseVersion,
            e.Summary,
            JsonSerializer.Deserialize<List<PatchOperationDto>>(e.OperationsJson, JsonOptions) ?? [],
            JsonSerializer.Deserialize<PipelineGraph>(e.ProposedGraphJson, JsonOptions)!,
            e.IsValid,
            JsonSerializer.Deserialize<List<string>>(e.ValidationErrorsJson, JsonOptions) ?? [],
            e.Status,
            e.CreatedAtUtc);
}
