using Hermes.Execution;
using Hermes.Pipeline;
using Hermes.Realtime;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddPipelineModule();
builder.Services.AddRealtimeModule(builder.Configuration);
builder.Services.AddExecutionModule();

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapPipelineEndpoints();
app.MapRealtimeEndpoints();
app.MapExecutionEndpoints();

app.Run();
