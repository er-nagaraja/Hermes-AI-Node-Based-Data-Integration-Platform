#!/bin/sh
set -eu

# Initializes isolated PostgreSQL roles and logical databases for the Hermes PoC
# as specified in Hermes_PoC_Architecture.md (Section 10: Persistence and security).

create_role_and_db() {
  role_name="$1"
  role_password="$2"
  db_name="$3"

  psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<-EOSQL
    DO \$\$
    BEGIN
      IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '${role_name}') THEN
        CREATE ROLE ${role_name} LOGIN PASSWORD '${role_password}';
      END IF;
    END
    \$\$;

    SELECT 'CREATE DATABASE ${db_name} OWNER ${role_name}'
    WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = '${db_name}')\gexec

    GRANT ALL PRIVILEGES ON DATABASE ${db_name} TO ${role_name};
EOSQL
}

create_role_and_db "hermes_identity"  "${IDENTITY_DB_PASSWORD:-hermes_identity_dev}"   "identity_db"
create_role_and_db "hermes_pipeline"  "${PIPELINE_DB_PASSWORD:-hermes_pipeline_dev}"   "pipeline_db"
create_role_and_db "hermes_agent"     "${AGENT_DB_PASSWORD:-hermes_agent_dev}"         "agent_db"
create_role_and_db "hermes_execution" "${EXECUTION_DB_PASSWORD:-hermes_execution_dev}" "execution_db"
create_role_and_db "temporal"         "${TEMPORAL_DB_PASSWORD:-temporal_dev}"          "temporal_db"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<-EOSQL
  SELECT 'CREATE DATABASE temporal_visibility OWNER temporal'
  WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'temporal_visibility')\gexec

  GRANT ALL PRIVILEGES ON DATABASE temporal_visibility TO temporal;
EOSQL
