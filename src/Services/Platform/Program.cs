using Hermes.Execution;
using Hermes.Messaging;
using Hermes.Pipeline;
using Hermes.Realtime;
using Hermes.Security;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHermesJwtAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddHermesAuthorizationPolicies();
builder.Services.AddHermesMessaging();

builder.Services.AddPipelineModule(builder.Configuration);
builder.Services.AddRealtimeModule(builder.Configuration);
builder.Services.AddExecutionModule(builder.Configuration);

var app = builder.Build();

await PipelineModuleExtensions.InitializePipelineDbAsync(app.Services);
await ExecutionModuleExtensions.InitializeExecutionDbAsync(app.Services);

app.UseAuthentication();
app.UseAuthorization();
app.UseWorkspaceIsolation();

app.MapDefaultEndpoints();
app.MapPipelineEndpoints();
app.MapRealtimeEndpoints();
app.MapExecutionEndpoints();

app.Run();
