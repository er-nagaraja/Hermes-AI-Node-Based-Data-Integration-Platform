# Hermes AI — Node-Based Data Integration Platform

**Document:** Proof of Concept implementation plan  
**Architecture:** .NET 10 LTS, C#, microservices, event-driven architecture  
**Initial use case:** SQLite → business transformations → Databricks  
**Status:** Proposed architecture; not yet integration-tested

## 1. Objective

Build an internal web-based data integration Platform-as-a-Service (PaaS) with a visual workflow editor and a conversational AI agent named Hermes. Users can create, configure, modify, validate, and execute pipelines manually or through natural language. External applications and AI agents can access authorized platform capabilities through MCP.

Every pipeline operation is represented as a reusable, configurable node, including start and end actions. Nodes are not required to be separate microservices.

## 2. Technology stack

| Layer | Technology |
|---|---|
| Runtime | .NET 10 LTS, C# |
| Frontend | Blazor WebAssembly, MudBlazor, Blazor.Diagrams |
| Backend | ASP.NET Core Web API |
| Gateway | YARP |
| Authentication | ASP.NET Core Identity, OpenIddict, OpenID Connect |
| Authorization | Roles, policies, workspace-scoped permissions |
| AI | Microsoft Agent Framework, Microsoft.Extensions.AI |
| Model providers | Local LLMs (Gemma 4 via Ollama) and any OpenAI-compatible local/self-hosted API (LM Studio, vLLM, llama.cpp) |
| Real-time | SignalR over WebSockets |
| Internal communication | gRPC, REST |
| Messaging | RabbitMQ |
| Workflow orchestration | Temporal .NET SDK |
| Persistence | PostgreSQL, Entity Framework Core |
| Cache / real-time backplane | Redis |
| SQLite | Microsoft.Data.Sqlite |
| Transformations | Typed C# transformation engine |
| Databricks | SQL Statement Execution API; staged bulk ingestion later |
| External integration | MCP C# SDK |
| Intermediate datasets | Shared persistent volume initially; S3-compatible object storage later |
| Observability | OpenTelemetry, .NET Aspire Dashboard; Grafana stack later |
| Deployment | Docker Compose; .NET Aspire for local orchestration; Kubernetes later |

## 3. System architecture

```mermaid
flowchart TD
    UI[Blazor Web: editor, chat, dashboard] <-->|REST / SignalR| GW[YARP Gateway]
    GW --> ID[Identity Service]
    GW --> PL[Pipeline Service]
    GW <-->|WebSocket| RT[Realtime Service]
    GW --> MCP[MCP Service]
    EXT[External applications and agents] --> GW
    RT <--> AI[Hermes AI Service]
    AI --> LLM[Local LLMs: Gemma 4 / Ollama / OpenAI-Compatible]
    AI --> PL
    MCP --> PL
    MCP --> EX[Execution Service]
    PL --> EX
    PL --> MQ[RabbitMQ]
    EX --> MQ
    MQ --> RT
    RT --> REDIS[Redis]
    EX --> T[Temporal Server]
    T --> W[Temporal Workers]
    W --> SQ[SQLite Source]
    W --> BL[Business Logic]
    W --> DBX[Databricks Destination]
    W --> OBJ[Dataset Storage]
    ID --> PG[(PostgreSQL: isolated databases)]
    PL --> PG
    AI --> PG
    EX --> PG
```

All services emit telemetry to OpenTelemetry. The gateway is the public entry point. Internal services enforce authorization independently; they do not trust the gateway alone.

## 4. Microservice boundaries

| Service | Responsibility |
|---|---|
| Hermes.Web | Visual editor, configuration forms, AI chat, execution dashboard |
| Hermes.Gateway | Routing, WebSocket proxying, rate limits |
| Hermes.Identity | Users, roles, OIDC tokens and permissions |
| Hermes.Pipeline | Node registry, graph CRUD, validation and versioning |
| Hermes.Agent | Model integration, conversations, planning, tool calls and approvals |
| Hermes.Realtime | SignalR streaming, UI synchronization and notifications |
| Hermes.Execution | Run lifecycle, Temporal client, execution metadata |
| Hermes.Worker | Temporal workflows and node activities |
| Hermes.Mcp | Authenticated tools for external clients |

For the first PoC, use six application deployment units: Web, Gateway, Identity, Platform API (Pipeline + Realtime + Execution API), Agent (including MCP), and Execution Worker. Keep logical boundaries separate in code so services can be split later.

## 5. Workflow editor

The frontend contains a node library, drag-and-drop canvas, dynamic node configuration forms, Hermes chat panel, and execution logs. Users can edit a workflow directly or approve AI-generated changes. The backend graph is the authoritative state.

```mermaid
flowchart LR
    A[Start] --> B[SQLite Connection / File Selection]
    B --> C[Business Logic]
    C --> D[Databricks Connection / Load]
    D --> E[End]
```

| Node type | Configuration and responsibility |
|---|---|
| `trigger.manual` | Start execution, optional run parameters |
| `source.sqlite` | Upload/select database snapshot, select table or read-only query, inspect schema, extract batches |
| `transform.business_logic` | Rename, merge, cast, filter, derive and remove columns; preview results |
| `destination.databricks` | Connection reference, warehouse, catalog, schema, table, write mode and merge keys |
| `action.end` | Run summary, record counts and completion status |

The cloud backend cannot read an arbitrary browser-local SQLite file. Upload a consistent SQLite snapshot (including committed WAL changes) or implement an authorized local connector later. Open uploaded files read-only and enforce size limits.

### Example transformation

Input: `id`, `first_name`, `last_name`, `email`, `created_at`.

- Rename `id` to `customer_id`.
- Combine names into `full_name`.
- Lowercase email and filter records without email addresses.
- Convert `created_at` to timestamp with explicit timezone and error policy.
- Add `source_system = SQLite` and remove original name columns.
- Load into `hermes.raw.customers` in Databricks using a stable merge key.

The initial workflow is technically ETL (transform before load). The generic graph can also support ELT by adding transformations after loading.

## 6. Generic node SDK

Every node definition includes a type, version, category, configuration JSON Schema, UI schema, input/output ports, capabilities and executor key. Node instances contain an ID, type/version, validated configuration and canvas position. Edges connect compatible ports.

```csharp
public interface IWorkflowNode
{
    string Type { get; }
    Task<ValidationResult> ValidateAsync(NodeContext context, CancellationToken ct);
    Task<NodePreview> PreviewAsync(NodeContext context, CancellationToken ct);
    Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken ct);
}
```

Lifecycle: Configure → Validate → Preview → Execute → Report.

Validate required configuration, port compatibility, graph acyclicity, reachability, schema compatibility and permissions before execution. Start with a linear DAG and extend to branching later. Use declarative transformations rather than executing arbitrary AI-generated C# or SQL.

## 7. Hermes AI and UI awareness

Hermes uses Microsoft Agent Framework and Microsoft.Extensions.AI with local LLMs (such as Gemma 4 via Ollama) or any OpenAI-compatible endpoint. The agent discovers available node types, UI configuration schemas and current pipeline state via structured tools, rather than arbitrary DOM manipulation.

```mermaid
flowchart TD
    A[User chat request] --> B[Discover pipeline and UI context]
    B --> C[Plan structured changes]
    C --> D[Validate proposed patch]
    D --> E{Human approval}
    E -->|Approve| F[Apply versioned patch via Pipeline API]
    E -->|Reject| C
    F --> G[Publish update event]
    G --> H[SignalR updates canvas]
```

Agent tools: `list_node_types`, `get_node_schema`, `get_ui_context`, `get_pipeline`, `propose_patch`, `add_node`, `update_node`, `remove_node`, `connect_nodes`, `discover_source_schema`, `preview_transformation`, `validate_pipeline`, `execute_pipeline`, `get_execution_status`.

A proposed patch carries a pipeline ID, base version, operations and approval requirement. Bind approval to the exact patch, user and version. Reject stale updates. The agent must not directly execute migration code or access raw credentials; it requests authorized operations via platform APIs.

## 8. Communication and event flow

| Protocol | Purpose |
|---|---|
| REST | Public CRUD and file upload |
| gRPC | Internal synchronous calls |
| RabbitMQ | Durable asynchronous business events |
| SignalR | Streaming chat, progress and graph updates |
| Redis | Cache and SignalR backplane |
| Temporal | Durable workflow and activity execution |
| MCP | External AI tools |

Example events: `chat.message`, `chat.delta`, `pipeline.patch.proposed`, `pipeline.patch.approved`, `pipeline.updated`, `node.execution.started`, `node.execution.progress`, `node.execution.completed`, `node.execution.failed`, `pipeline.execution.completed`.

Use correlation IDs, event IDs and workspace IDs. Use an outbox for durable business events and idempotent consumers. On reconnect, clients fetch authoritative state before resuming updates.

## 9. Temporal execution

The execution service starts a generic `PipelineWorkflow` with an immutable approved pipeline version. The workflow determines dependency order and dispatches activities to registered node executors. All external I/O occurs in activities, not deterministic workflow code.

| Task queue | Responsibility |
|---|---|
| `pipeline-workflows` | Graph orchestration |
| `source-workers` | SQLite extraction |
| `transform-workers` | Business logic |
| `destination-workers` | Databricks load |
| `action-workers` | Start/end actions |

Initially one worker deployment can host these queues. Scale independently later. Configure activity timeouts, heartbeats, cancellation and bounded retries. Do not pass entire datasets through workflow history, Redis or WebSockets; pass references, schema and statistics. Use immutable intermediate files and per-run identifiers. Databricks retries must use idempotent staging and merge operations; validate unique keys before merge. Destructive overwrite requires explicit authorization.

## 10. Persistence and security

| Database | Owner / contents |
|---|---|
| `identity_db` | Users, roles, workspace permissions |
| `pipeline_db` | Pipelines, versions, node definitions, connection references |
| `agent_db` | Chat sessions, messages, approvals |
| `execution_db` | Runs, node results, dataset metadata |
| `temporal_db` | Temporal-managed workflow history |

Use separate database credentials and logical databases on one PostgreSQL server for the PoC. Services access other domains through APIs or events, not direct queries. Configure Temporal visibility storage as required by its deployment.

Use OIDC Authorization Code + PKCE for browser login, scoped access tokens, service identities, and workspace isolation. Keep local LLM API keys (when configured) and Databricks credentials server-side; store secret references rather than plaintext in graphs. Use TLS, upload limits, read-only source access and audit logs. Do not send raw customer rows or secrets to AI models by default. Treat source data and tool results as untrusted input.

## 11. MCP integration

Expose authenticated MCP tools through the gateway using the MCP C# SDK and Streamable HTTP transport. Suggested tools: list/create/update pipelines, discover nodes, validate/preview a pipeline, request execution, cancel execution, and get status. External clients use the same validation, permissions and approval requirements as the UI. Do not expose unrestricted shell, SQL or credential access.

## 12. Observability

```mermaid
flowchart LR
    S[All .NET services and workers] --> O[OpenTelemetry / OTLP]
    O --> A[Aspire Dashboard: PoC]
    O -. production .-> C[OTel Collector]
    C --> T[Tempo traces]
    C --> P[Prometheus metrics]
    C --> L[Loki logs]
    T --> G[Grafana]
    P --> G
    L --> G
```

Track AI model/provider, request latency, token usage (when reported), estimated inference cost, tool calls, tool outcomes, approvals, errors and retries. Correlate frontend request → gateway → agent → model/tool → pipeline → Temporal activities. Record pipeline/node duration, row counts, failures and retry count. Instrument custom tools and activity boundaries as needed; asynchronous messages and workflows may require explicit trace propagation or span links. Redact prompts, responses, secrets and customer records by default. Aspire Dashboard is for development; use persistent telemetry backends for production.

## 13. Docker deployment

Initial Docker Compose services:

- `hermes-web`, `hermes-gateway`, `hermes-identity`, `hermes-platform`, `hermes-agent`, `hermes-worker`
- `postgres`, `redis`, `rabbitmq`, `temporal-server`, `temporal-ui`, `aspire-dashboard`
- Shared dataset volume (or S3-compatible storage if workers need independent hosts)

Expose only necessary gateway ports; keep databases, brokers and monitoring interfaces private or authenticated. Add health checks, persistent volumes, resource limits and configuration via environment variables/secrets. .NET Aspire can model local dependencies and launch the development environment; Docker Compose is the initial deployment definition.

## 14. Repository structure

```text
Hermes/
├── src/
│   ├── Web/Hermes.Web/
│   ├── Gateway/Hermes.Gateway/
│   ├── Services/
│   │   ├── Identity/
│   │   ├── Pipeline/
│   │   ├── Agent/
│   │   ├── Realtime/
│   │   ├── Execution/
│   │   └── MCP/
│   ├── Workers/
│   │   ├── PipelineWorker/
│   │   ├── SourceWorker/
│   │   ├── TransformationWorker/
│   │   └── DestinationWorker/
│   ├── Nodes/
│   │   ├── Core/
│   │   ├── Start/
│   │   ├── SQLite/
│   │   ├── BusinessLogic/
│   │   ├── Databricks/
│   │   └── End/
│   └── BuildingBlocks/
│       ├── Contracts/
│       ├── Messaging/
│       ├── Security/
│       └── Observability/
├── aspire/
│   ├── Hermes.AppHost/
│   └── Hermes.ServiceDefaults/
├── infrastructure/
│   ├── docker/
│   └── kubernetes/
├── tests/
├── docs/
├── docker-compose.yml
└── Hermes.sln
```

## 15. Implementation roadmap

### Phase 1 — Foundation
- [x] Initialize solution, service boundaries and shared contracts.
- [x] Set up Docker, PostgreSQL, Redis, RabbitMQ, Temporal and Aspire.
- [x] Implement gateway, OIDC login and workspace permissions.
- [x] Validate Blazor diagram editor, local LLM integration (Gemma 4 / OpenAI-compatible); Databricks SQL dry-run validated (live Databricks target requires workspace credentials).

### Phase 2 — Visual pipeline
- [x] Implement node registry and JSON schemas.
- [x] Build canvas, node library and dynamic configuration forms.
- [x] Implement versioned pipeline CRUD and validation.

### Phase 3 — Execution
- [x] Implement all five PoC node types.
- [x] Implement SQLite schema discovery, extraction and preview.
- [x] Implement declarative C# transformations.
- [x] Implement Databricks SQL load and idempotent merge (dry-run verified; live Databricks workspace configurable via `.env`).
- [x] Integrate Temporal workflows, progress, retries and cancellation.

### Phase 4 — AI and real-time UI
- [x] Integrate Hermes with local LLMs (Gemma 4 / Ollama / OpenAI-compatible endpoints) and agent tools.
- [x] Implement UI context registry, structured patches and approval.
- [x] Implement SignalR chat streaming, canvas synchronization and execution events.

### Phase 5 — MCP and observability
- [x] Expose scoped MCP tools.
- [x] Instrument AI calls, tools, services and Temporal activities.
- [x] Verify end-to-end traces, metrics, logs and secret redaction.

### Phase 6 — Testing and demonstration
- [x] Create synthetic SQLite customer dataset.
- [ ] Test manual and AI-created pipelines against a real Databricks target.
- [x] Verify transformed schema, row counts and duplicate prevention.
- [x] Test unauthorized operations, stale patches, reconnect and failure recovery.
- [x] Document setup (`docs/SETUP_AND_DEMO.md` & `docs/verify-poc.sh`); live demonstration recording optional.

## 16. Acceptance criteria

- User can authenticate and create a pipeline using five connected nodes.
- Hermes can create and modify the same pipeline from chat with user approval.
- SQLite upload and schema discovery work using a synthetic dataset.
- Transformation preview matches the loaded schema and records.
- Temporal executes the approved graph and recovers from a simulated transient failure without duplicate target records.
- SignalR displays real-time node states and chat updates.
- Authorized MCP clients can inspect and request execution; unauthorized requests are rejected.
- Observability correlates the AI interaction, tool calls and execution run without exposing sensitive payloads.
- The PoC can be launched using documented Docker Compose configuration.

## 17. Scope, assumptions and open decisions

- Initial scope: single workspace, linear DAG, uploaded SQLite snapshot, structured transformations and one Databricks destination.
- Real integration requires a running local LLM provider (e.g., Ollama with `gemma4`, LM Studio, vLLM, or llama.cpp) and Databricks workspace, warehouse and credentials.
- Blazor.Diagrams compatibility, Agent Framework package/provider versions, MCP transport/auth configuration and Databricks loading behavior must be verified in a technical spike.
- YARP, OpenIddict, RabbitMQ, gRPC, object storage and the specific Blazor libraries are proposed design choices, not mandatory requirements.
- Snowflake, additional connectors, local model providers, advanced branching, arbitrary code nodes, independent worker scaling and Kubernetes remain future enhancements.
- No implementation, benchmark or integration test is claimed complete by this document.

The goal is a reusable AI-aware workflow platform, not a one-off SQLite-to-Databricks migration script.
