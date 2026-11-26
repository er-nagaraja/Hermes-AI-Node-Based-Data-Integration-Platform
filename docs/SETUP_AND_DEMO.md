# Hermes AI — Setup, Verification & Demo Guide

This guide explains how to launch the full **Hermes AI** PoC, verify all acceptance criteria from [Hermes_PoC_Architecture.md](../Hermes_PoC_Architecture.md), and demonstrate the end-to-end platform.

---

## 1. Prerequisites

1. **.NET 11 SDK** (`11.0.100+`) + `wasm-tools` workload (`dotnet workload install wasm-tools`)
2. **Docker Engine & Docker Compose v2**
3. **Local LLM (Docker Model Runner CUDA)**:
   ```bash
   docker model pull ai/gemma4:e2b-q4_K_M
   curl -s http://127.0.0.1:12434/engines/v1/models
   ```
   *(Or use Ollama via `docker compose --profile llm up -d` and update `.env`.)*
4. *(Optional, for live Databricks load instead of validated dry-run)* Set `DATABRICKS_HOST`, `DATABRICKS_WAREHOUSE_ID`, and `DATABRICKS_TOKEN` in `.env`.

---

## 2. Build, Test & Launch

```bash
cp -n .env.example .env
dotnet build Hermes.sln
dotnet test --solution Hermes.sln
docker compose --profile apps up -d --build
docker compose --profile apps ps
```

### Local UI & Service Endpoints

| Component | URL |
|---|---|
| **Hermes Web UI & Gateway** | `http://localhost:8080` |
| **Visual Pipeline Editor + AI + MCP** | `http://localhost:8080/pipelines` |
| **Aspire Dashboard (OTel Logs/Traces/Metrics)** | `http://127.0.0.1:18888` |
| **Temporal Web UI** | `http://127.0.0.1:8233` |
| **RabbitMQ Management** | `http://127.0.0.1:15672` (`hermes` / `rabbitmq_dev_only`) |
| **Docker Model Runner (Gemma 4)** | `http://127.0.0.1:12434/engines/v1` |

### Dev Accounts (`Hermes.Identity`)
- **Owner (`admin@hermes.local` / `HermesDev!123`)**: Full pipeline CRUD, execution, Hermes AI, and MCP access.
- **Viewer (`viewer@hermes.local` / `HermesDev!123`)**: Read-only pipeline/chat access (`pipeline:write`, `pipeline:execute`, and `mcp:access` are withheld).

---

## 3. Automated Live Smoke Verification

Run the end-to-end smoke script against the running Docker Compose stack:

```bash
./docs/verify-poc.sh
```

This checks:
- Unauthenticated rejections (`401`) on `/api/platform/nodes`, `/api/agent/status`, and `/mcp/status`
- Cross-workspace `X-Hermes-Workspace-Id` rejection (`403`)
- Stale version update rejection (`409 Conflict`)
- Synthetic SQLite upload (`samples/customers_sample.db`), transformation preview, and Temporal execution
- Authenticated MCP `initialize` and `tools/list`

---

## 4. Interactive Demonstration Walkthrough

1. **Authenticate:** Open `http://localhost:8080/pipelines` and sign in as `admin@hermes.local` / `HermesDev!123` (OIDC Authorization Code + PKCE).
2. **Upload & Preview SQLite:** Click the `sqlite-1` node, upload [customers_sample.db](../samples/customers_sample.db) from the **Config** tab, and click **Preview** (`8` customer rows).
3. **Transform & Run Manually:** Select `transform-1`, inspect/update `rulesJson` (e.g., add `combine`, `lowercase`, `filter_not_empty`, `cast_timestamp`, `derive`, `drop`), click **Save Version**, then click **Run Pipeline** and **Refresh Status** (or view live SignalR completion & Temporal history at `http://127.0.0.1:8233`).
4. **Modify via Hermes AI + Human Approval:** Switch to the **Hermes AI** tab, ask Hermes to modify `transform-1` rules, review the **Pending** patch proposal card, and click **Approve** (canvas updates live via SignalR).
5. **External MCP Access:** Switch to the **MCP** tab, click **Test `/mcp/status`**, and click **Copy MCP Config** to paste into `.vscode/mcp.json` or any Streamable HTTP MCP client.
6. **Observability:** Open **Aspire Dashboard** (`http://127.0.0.1:18888`) → **Traces**, **Metrics**, and **Structured Logs** to inspect correlated spans without exposed prompts, customer rows, or secrets.
