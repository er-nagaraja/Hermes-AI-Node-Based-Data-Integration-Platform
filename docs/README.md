# Hermes AI Documentation

- [Architecture Specification](../Hermes_PoC_Architecture.md)
- [Local Development Requirements](../LOCAL_DEV_REQUIREMENTS.md)
- [Docker Compose Setup](../docker-compose.yml)

## Quick Start

1. Restore and build the .NET 11 solution:
   ```bash
   dotnet restore Hermes.sln
   dotnet build Hermes.sln
   dotnet test --solution Hermes.sln
   ```
2. Start local infrastructure containers:
   ```bash
   cp .env.example .env
   docker compose up -d
   ```
3. Build and run all PoC services in Docker:
   ```bash
   docker compose --profile apps up -d --build
   ```
