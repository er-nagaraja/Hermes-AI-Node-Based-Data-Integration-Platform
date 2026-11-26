using Hermes.Contracts;
using Hermes.Nodes.BusinessLogic;
using Hermes.Nodes.Databricks;
using Hermes.Nodes.End;
using Hermes.Nodes.SQLite;
using Hermes.Nodes.Start;
using Hermes.Workers.Destination;
using Hermes.Workers.Pipeline;
using Hermes.Workers.Source;
using Hermes.Workers.Transformation;
using Temporalio.Extensions.Hosting;
using Temporalio.Extensions.OpenTelemetry;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHttpClient("Databricks");

builder.Services.AddSingleton<TriggerManualNode>();
builder.Services.AddSingleton<SqliteSourceNode>();
builder.Services.AddSingleton<BusinessLogicTransformNode>();
builder.Services.AddSingleton<DatabricksDestinationNode>();
builder.Services.AddSingleton<ActionEndNode>();

var targetHost = builder.Configuration["Temporal:TargetHost"] ?? "localhost:7233";
var temporalNamespace = builder.Configuration["Temporal:Namespace"] ?? "default";

builder.Services
    .AddHostedTemporalWorker(targetHost, temporalNamespace, TemporalTaskQueues.PipelineWorkflows)
    .AddWorkflow<PipelineWorkflow>()
    .ConfigureOptions(options => options.Interceptors = [new TracingInterceptor()]);

builder.Services
    .AddHostedTemporalWorker(targetHost, temporalNamespace, TemporalTaskQueues.ActionWorkers)
    .AddScopedActivities<ActionActivities>()
    .ConfigureOptions(options => options.Interceptors = [new TracingInterceptor()]);

builder.Services
    .AddHostedTemporalWorker(targetHost, temporalNamespace, TemporalTaskQueues.SourceWorkers)
    .AddScopedActivities<SourceActivities>()
    .ConfigureOptions(options => options.Interceptors = [new TracingInterceptor()]);

builder.Services
    .AddHostedTemporalWorker(targetHost, temporalNamespace, TemporalTaskQueues.TransformWorkers)
    .AddScopedActivities<TransformationActivities>()
    .ConfigureOptions(options => options.Interceptors = [new TracingInterceptor()]);

builder.Services
    .AddHostedTemporalWorker(targetHost, temporalNamespace, TemporalTaskQueues.DestinationWorkers)
    .AddScopedActivities<DestinationActivities>()
    .ConfigureOptions(options => options.Interceptors = [new TracingInterceptor()]);

var host = builder.Build();
await host.RunAsync();
