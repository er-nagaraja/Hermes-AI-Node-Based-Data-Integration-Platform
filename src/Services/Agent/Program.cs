using System.ClientModel;
using Hermes.Agent.Data;
using Hermes.Agent.Endpoints;
using Hermes.Agent.Services;
using Hermes.Contracts;
using Hermes.Mcp;
using Hermes.Messaging;
using Hermes.Observability;
using Hermes.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHermesJwtAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddHermesAuthorizationPolicies();
builder.Services.AddHermesMessaging();
builder.Services.AddHermesMcpModule();
builder.Services.AddHttpContextAccessor();

var agentDbConn = builder.Configuration.GetConnectionString("AgentDb")
    ?? throw new InvalidOperationException("ConnectionStrings:AgentDb is required.");
builder.Services.AddDbContext<AgentDbContext>(options => options.UseNpgsql(agentDbConn));

var platformBaseUrl = builder.Configuration["Services:Platform"] ?? "http://localhost:8080";
builder.Services.AddHttpClient<PlatformApiClient>(client =>
{
    client.BaseAddress = new Uri(platformBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddScoped<IPlatformGateway>(sp => sp.GetRequiredService<PlatformApiClient>());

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
        .UseOpenTelemetry(
            sourceName: TelemetryConstants.ActivitySourceName,
            configure: otel => otel.EnableSensitiveData = false)
        .UseFunctionInvocation(configure: client =>
        {
            client.IncludeDetailedErrors = builder.Environment.IsDevelopment();
        })
        .Build(sp);
});

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
    await db.Database.EnsureCreatedAsync();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseWorkspaceIsolation();

app.MapDefaultEndpoints();
app.MapHermesMcpEndpoints();
app.MapAgentEndpoints();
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
