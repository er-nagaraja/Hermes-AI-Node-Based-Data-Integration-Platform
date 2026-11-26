using System.ClientModel;
using Hermes.Mcp;
using Hermes.Security;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHermesJwtAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddHermesAuthorizationPolicies();
builder.Services.AddHermesMcpModule();

builder.Services.AddSingleton<IChatClient>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var provider = (config["LLM:Provider"] ?? "openai-compatible").Trim().ToLowerInvariant();
    var endpoint = config["LLM:Endpoint"] ?? "http://localhost:12434/engines/v1";
    var modelId = config["LLM:ModelId"] ?? "docker.io/ai/gemma4:e2b-q4_K_M";
    var apiKey = config["LLM:ApiKey"] ?? "local-llm";

    IChatClient innerClient = provider switch
    {
        "openai" or "openai-compatible" => new OpenAIClient(
                new ApiKeyCredential(string.IsNullOrWhiteSpace(apiKey) ? "local-llm" : apiKey),
                new OpenAIClientOptions { Endpoint = new Uri(endpoint) })
            .GetChatClient(modelId)
            .AsIChatClient(),
        _ => new OllamaApiClient(new Uri(endpoint), modelId)
    };

    return new ChatClientBuilder(innerClient)
        .UseFunctionInvocation()
        .Build(sp);
});

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.UseWorkspaceIsolation();

app.MapDefaultEndpoints();
app.MapHermesMcpEndpoints();
app.MapGet("/api/agent/status", (IConfiguration config, IWorkspaceContextAccessor workspace) => Results.Ok(new
{
    service = "Hermes.Agent",
    status = "ready",
    llmProvider = config["LLM:Provider"] ?? "openai-compatible",
    llmModel = config["LLM:ModelId"] ?? "docker.io/ai/gemma4:e2b-q4_K_M",
    workspaceId = workspace.Current?.WorkspaceId
}))
.RequireAuthorization(SecurityConstants.Policies.AgentChat);

app.Run();
