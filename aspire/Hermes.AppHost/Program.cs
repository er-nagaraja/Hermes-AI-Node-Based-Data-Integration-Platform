using Aspire.Hosting;

var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres");
var identityDb = postgres.AddDatabase("identity-db", "identity_db");
var pipelineDb = postgres.AddDatabase("pipeline-db", "pipeline_db");
var agentDb = postgres.AddDatabase("agent-db", "agent_db");
var executionDb = postgres.AddDatabase("execution-db", "execution_db");

var redis = builder.AddRedis("redis");
var rabbitmq = builder.AddRabbitMQ("rabbitmq");

// Aspire 17 polyglot / decoupled .NET project hosting:
// Register Gateway, Web, Identity, Platform, Agent, and Worker via AddDotnetProject
// once service endpoints and environment wiring are finalized.
_ = (identityDb, pipelineDb, agentDb, executionDb, redis, rabbitmq);

builder.Build().Run();
