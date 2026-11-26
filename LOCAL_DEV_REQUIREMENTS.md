# Hermes AI — Local Development Requirements & Package List

This document lists the local system prerequisites, CLI tools, .NET NuGet packages (with latest verified stable versions as of **November 2026**), container images, and external integration credentials required to develop and run the **Hermes AI** PoC described in [Hermes_PoC_Architecture.md](./Hermes_PoC_Architecture.md).

---

## 1. Local System & Runtime Prerequisites

> **Note:** On the current machine, neither `dotnet` nor `docker` was detected in `PATH`. Install the items below before running the stack or scaffolding the `.NET 11` solution. *(If strict LTS support is preferred over latest features, `.NET 10 LTS` remains supported alongside `.NET 11 STS`.)*

| Requirement | Latest Version (Nov 2026) | Purpose |
|---|---|---|
| **.NET SDK** | **.NET 11 (`11.0.0`, C# 15)** | Build and run all backend APIs, Blazor WASM, workers, and Aspire AppHost |
| **Blazor WASM Workload** | `dotnet workload install wasm-tools` | AOT / WebAssembly build tooling for `Hermes.Web` |
| **Docker Engine & Compose** | Docker Engine 27+ & Compose v2 (`docker compose`) | Run local PostgreSQL, Redis, RabbitMQ, Temporal, Aspire Dashboard, and app containers |
| **Git** | 2.45+ | Version control |
| **IDE (pick one)** | VS Code + C# Dev Kit, JetBrains Rider, or Visual Studio | C#, Razor/Blazor, and container debugging |
| **Temporal CLI** *(optional)* | `temporal` CLI | Inspect local workflows/namespaces (`temporal workflow list`) |
| **SQLite CLI / DB Browser** *(optional)* | `sqlite3` | Create and inspect synthetic SQLite customer test databases |

### Ubuntu / Debian Quick Install Commands

```bash
# 1. .NET 11 SDK (latest GA release: 11.0.0)
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 11.0
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH"

# Verify .NET and install Blazor WASM tooling
dotnet --version
dotnet workload install wasm-tools

# 2. Optional .NET developer tools (EF Core migrations & Aspire CLI)
dotnet tool install --global dotnet-ef
dotnet tool install --global Aspire.Cli

# 3. Docker Engine + Compose v2 plugin
# Follow https://docs.docker.com/engine/install/ubuntu/
docker --version
docker compose version
```

---

## 2. .NET NuGet Packages by Layer & Service

Use Central Package Management (`Directory.Packages.props`) once `Hermes.sln` is initialized so versions stay aligned across all projects.

### 2.1 Shared BuildingBlocks (`Observability`, `Contracts`, `Messaging`, `Security`)

| Package ID | Latest Version | Layer / Project | Purpose |
|---|---:|---|---|
| `OpenTelemetry.Extensions.Hosting` | `1.21.0` | `Hermes.ServiceDefaults` / `Observability` | OTel SDK host integration |
| `OpenTelemetry.Exporter.OpenTelemetryProtocol` | `1.21.0` | `Hermes.ServiceDefaults` / `Observability` | OTLP export to Aspire Dashboard / OTel Collector |
| `OpenTelemetry.Instrumentation.AspNetCore` | `1.x` *(latest compatible with OTel 1.21.0)* | `Hermes.ServiceDefaults` | HTTP server traces & metrics |
| `OpenTelemetry.Instrumentation.Http` | `1.x` *(latest compatible with OTel 1.21.0)* | `Hermes.ServiceDefaults` | Outbound HTTP client instrumentation |
| `OpenTelemetry.Instrumentation.Runtime` | `1.x` *(latest compatible with OTel 1.21.0)* | `Hermes.ServiceDefaults` | .NET GC, thread pool, and runtime metrics |
| `OpenTelemetry.Instrumentation.EntityFrameworkCore` | `1.x` *(latest compatible with OTel 1.21.0)* | `Observability` | Database span instrumentation |
| `Microsoft.Extensions.Http.Resilience` | `11.0.1` | `Hermes.ServiceDefaults` | Standard retries, circuit breakers, timeouts |
| `Microsoft.Extensions.ServiceDiscovery` | `11.0.x` | `Hermes.ServiceDefaults` | Service endpoint resolution |
| `RabbitMQ.Client` | `7.3.0` | `Messaging` | Durable business event publishing/consuming |
| `Grpc.AspNetCore` | `2.85.0` | `Contracts` / Internal Services | Internal synchronous gRPC endpoints |
| `Grpc.Net.ClientFactory` | `2.85.0` | Internal Service Clients | Typed gRPC client factory |
| `Google.Protobuf` / `Grpc.Tools` | latest compatible with `Grpc.AspNetCore 2.85.0` | `Contracts` | `.proto` contract compilation |
| `FluentValidation` | `12.2.0` | `Contracts` / `Pipeline` | Graph and configuration validation rules |

### 2.2 Aspire Local Orchestration (`aspire/Hermes.AppHost`)

| Package ID | Latest Version | Purpose |
|---|---:|---|
| `Aspire.Hosting.AppHost` | `17.0.0` | Local distributed app orchestration (uses `Microsoft.NET.Sdk`, not obsolete `Aspire.AppHost.Sdk`) |
| `Aspire.Hosting.Dotnet` | `17.0.0` | Project orchestration (`AddDotnetProject`) |
| `Aspire.Hosting.PostgreSQL` | `17.0.0` | Local PostgreSQL container resource |
| `Aspire.Hosting.Redis` | `17.0.0` | Local Redis container resource |
| `Aspire.Hosting.RabbitMQ` | `17.0.0` | Local RabbitMQ container resource |

### 2.3 Frontend (`src/Web/Hermes.Web` — Blazor WebAssembly)

| Package ID | Latest Version | Purpose |
|---|---:|---|
| `Microsoft.AspNetCore.Components.WebAssembly` | `11.0.0` | Blazor WASM runtime |
| `Microsoft.AspNetCore.Components.WebAssembly.Authentication` | `11.0.0` | OIDC Authorization Code + PKCE browser auth |
| `Microsoft.AspNetCore.SignalR.Client` | `11.0.0` | Real-time chat streaming & execution progress |
| `MudBlazor` | `9.14.0` | Material Design UI components, forms, dialogs, logs viewer |
| `Z.Blazor.Diagrams` | `3.0.5` | Interactive node/port drag-and-drop workflow canvas (.NET 11 compatible) |

### 2.4 Gateway (`src/Gateway/Hermes.Gateway`)

| Package ID | Latest Version | Purpose |
|---|---:|---|
| `Yarp.ReverseProxy` | `2.3.0` | Reverse proxy routing, WebSocket/SignalR proxying, transforms |
| `Microsoft.AspNetCore.Authentication.JwtBearer` | `11.0.0` | Edge JWT validation & claim forwarding |

### 2.5 Identity Service (`src/Services/Identity`)

| Package ID | Latest Version | Purpose |
|---|---:|---|
| `Microsoft.AspNetCore.Identity.EntityFrameworkCore` | `11.0.0` | ASP.NET Core Identity user/role store |
| `OpenIddict.AspNetCore` | `7.9.0` *(8.0.0 in preview)* | OAuth 2.0 / OIDC authorization server & token validation |
| `OpenIddict.EntityFrameworkCore` | `7.9.0` | Persistent OpenIddict stores in `identity_db` |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | `11.0.0` | PostgreSQL EF Core provider |
| `Microsoft.EntityFrameworkCore.Design` | `11.0.0` | EF Core migration generation |

### 2.6 Platform API (`Pipeline` + `Realtime` + `Execution`)

| Package ID | Latest Version | Purpose |
|---|---:|---|
| `Npgsql.EntityFrameworkCore.PostgreSQL` | `11.0.0` | EF Core persistence for `pipeline_db` and `execution_db` |
| `Microsoft.EntityFrameworkCore.Design` | `11.0.0` | EF Core migration generation |
| `Microsoft.AspNetCore.Authentication.JwtBearer` | `11.0.0` | Independent service-level token/workspace authorization |
| `Microsoft.AspNetCore.SignalR.StackExchangeRedis` | `11.0.0` | Redis backplane for SignalR scale-out |
| `StackExchange.Redis` | `3.4.20` | Caching & state coordination |
| `Temporalio` | `1.22.0` | Temporal client to start/cancel/query `PipelineWorkflow` |
| `Temporalio.Extensions.OpenTelemetry` | `1.22.0` | Trace propagation across Temporal client calls |
| `NJsonSchema` *(or `JsonSchema.Net`)* | latest | Node configuration JSON Schema generation & validation |

### 2.7 Agent & MCP Service (`src/Services/Agent` + `src/Services/MCP`)

| Package ID | Latest Version | Purpose |
|---|---:|---|
| `Microsoft.Extensions.AI` | `11.0.1` | Unified `IChatClient`, tool calling, middleware, telemetry |
| `Microsoft.Extensions.AI.Abstractions` | `11.0.1` | Core AI primitives (`IChatClient`, `AIFunction`) |
| `Microsoft.Extensions.AI.OpenAI` | `11.0.1` | `IChatClient` adapter for any OpenAI-compatible local LLM (`/v1` via LM Studio, vLLM, llama.cpp, Ollama) |
| `Microsoft.Agents.AI` | `1.28.0` | Microsoft Agent Framework hosting & orchestration |
| `Microsoft.Agents.AI.Abstractions` | `1.28.0` | Core agent abstractions |
| `Microsoft.Agents.AI.Workflows` | `1.28.0` | Multi-step planning / approval workflows |
| `OllamaSharp` | `5.5.2` | Native `IChatClient` provider for local Ollama models (e.g. `gemma4:e4b`, `gemma4:12b`, `gemma4:26b`) |
| `ModelContextProtocol` | `2.4.0` | Official MCP C# SDK (DI, hosting, tool attributes) |
| `ModelContextProtocol.AspNetCore` | `2.4.0` | Streamable HTTP MCP server endpoints |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | `11.0.0` | EF Core persistence for `agent_db` |

### 2.8 Execution Worker & Workflow Nodes (`src/Workers/*`, `src/Nodes/*`)

| Package ID | Latest Version | Purpose |
|---|---:|---|
| `Temporalio` | `1.22.0` | Temporal worker, `[Workflow]`, `[Activity]` definitions |
| `Temporalio.Extensions.Hosting` | `1.22.0` | Generic host / DI worker hosting |
| `Temporalio.Extensions.OpenTelemetry` | `1.22.0` | Distributed tracing across workflow & activity boundaries |
| `Microsoft.Data.Sqlite` | `11.0.0` | Read-only SQLite snapshot schema discovery & batch extraction |
| `System.Net.Http.Json` / `Microsoft.Extensions.Http` | `11.0.x` | Databricks SQL Statement Execution REST API client |
| `CsvHelper` *(or `Parquet.Net`)* | latest | Intermediate staged dataset serialization on shared volume |

### 2.9 Testing (`tests/*`)

| Package ID | Latest Version | Purpose |
|---|---:|---|
| `xunit.v3` | `4.0.3` | Unit and integration test framework |
| `xunit.runner.visualstudio` | latest compatible with `xunit.v3` | Test Explorer / `dotnet test` integration |
| `Microsoft.NET.Test.Sdk` | latest | Test host |
| `Testcontainers.PostgreSql` | `4.17.0` | Ephemeral PostgreSQL integration tests |
| `Testcontainers.RabbitMq` | `4.17.0` | Ephemeral RabbitMQ integration tests |
| `Testcontainers.Redis` | `4.17.0` | Ephemeral Redis integration tests |
| `Microsoft.AspNetCore.Mvc.Testing` | `11.0.0` | In-memory API / Gateway / MCP integration tests |
| `bunit` | `2.15.2` | Blazor component unit testing (.NET 11 compatible) |

---

## 3. Docker Images (Managed via `docker-compose.yml`)

| Service | Image Tag (Nov 2026) | Default Local Endpoint |
|---|---|---|
| `postgres` | `postgres:19-alpine` | `127.0.0.1:5432` |
| `redis` | `redis:8-alpine` | `127.0.0.1:6379` |
| `rabbitmq` | `rabbitmq:4-management-alpine` | `127.0.0.1:5672` (AMQP), `http://127.0.0.1:15672` (UI) |
| `temporal-server` | `temporalio/auto-setup:latest` | `127.0.0.1:7233` (gRPC) |
| `temporal-ui` | `temporalio/ui:2.58.1` | `http://127.0.0.1:8233` |
| `aspire-dashboard` | `mcr.microsoft.com/aspire/dashboard:17.0` | `http://127.0.0.1:18888` (UI), `127.0.0.1:4317` (OTLP gRPC), `127.0.0.1:4318` (OTLP HTTP) |
| `ollama` *(optional `--profile llm`)* | `ollama/ollama:latest` | `http://127.0.0.1:11434` (Native & OpenAI-compatible `/v1` API) |

---

## 4. Local LLM & External Credentials (for End-to-End PoC)

1. **Local LLM Provider (Docker Model Runner, Ollama / Gemma 4, or any OpenAI-compatible server)**
   - **Docker Model Runner (detected running on `127.0.0.1:12434` with CUDA):**
     ```bash
     docker model pull ai/gemma4:e2b-q4_K_M
     docker model list
     ```
     Uses `LLM_PROVIDER=openai-compatible`, `LLM_ENDPOINT=http://localhost:12434/engines/v1` (or `http://host.docker.internal:12434/engines/v1` from containers), `LLM_MODEL_ID=docker.io/ai/gemma4:e2b-q4_K_M`.
   - **Ollama (alternative for Gemma 4):**
     ```bash
     # Host install or via Docker (`docker compose --profile llm up -d`)
     ollama pull gemma4:12b   # or gemma4:e4b for lighter laptops / gemma4:26b for larger GPUs
     ```
     Configure `LLM_PROVIDER=ollama`, `LLM_ENDPOINT=http://localhost:11434` (or `http://host.docker.internal:11434` from containers), `LLM_MODEL_ID=gemma4:12b`.
   - **Any other OpenAI-compatible local server (LM Studio, vLLM, llama.cpp, LocalAI):**
     Configure `LLM_PROVIDER=openai-compatible`, `LLM_ENDPOINT=http://localhost:<port>/v1`, `LLM_MODEL_ID=<your-model-name>`, and `LLM_API_KEY=<key-or-placeholder>`.
2. **Databricks Workspace**
   - Workspace URL (`https://<workspace>.cloud.databricks.com`)
   - SQL Warehouse ID
   - Personal Access Token (PAT) or Service Principal OAuth token with `USE CATALOG`, `USE SCHEMA`, `CREATE TABLE`, `MODIFY`, `SELECT` on `hermes.raw.*`
