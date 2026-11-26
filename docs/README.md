# Hermes AI Documentation

- [Architecture Specification](../Hermes_PoC_Architecture.md)
- [Setup, Verification & Demo Guide](./SETUP_AND_DEMO.md)
- [Live Smoke Verification Script](./verify-poc.sh)
- [Local Development Requirements](../LOCAL_DEV_REQUIREMENTS.md)
- [Docker Compose Setup](../docker-compose.yml)

## Quick Start

1. Restore, build, and test the `.NET 11` solution:
   ```bash
   dotnet restore Hermes.sln
   dotnet build Hermes.sln
   dotnet test --solution Hermes.sln
   ```
2. Start all infrastructure and PoC application containers:
   ```bash
   cp -n .env.example .env
   docker compose --profile apps up -d --build
   ```
3. Run the live smoke verification checks:
   ```bash
   ./docs/verify-poc.sh
   ```
