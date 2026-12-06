#!/bin/bash
# Local development services: the Azure SQL Database engine and the Azure Storage
# emulator (Azurite), both as containers. Nothing here talks to Azure.
#
#   scripts/dev-services.sh up      start (or create) both containers
#   scripts/dev-services.sh down    stop them, keeping their data
#   scripts/dev-services.sh reset   remove them and their data
#   scripts/dev-services.sh sql     open a sqlcmd prompt on the dev database
#
# Needs a Docker-compatible runtime. On an Apple Silicon Mac:
#   brew install colima docker && colima start --cpu 2 --memory 4
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ENV_FILE="$ROOT/.dev-services.env"          # git-ignored; holds the local sa password
SQL_NAME=ordertracker-sql
BLOB_NAME=ordertracker-azurite
SQL_IMAGE=mcr.microsoft.com/mssql/azure-sql-db-server:latest
BLOB_IMAGE=mcr.microsoft.com/azure-storage/azurite:latest
DB_NAME=OrderTracker
SQLCMD=/opt/mssql-tools18/bin/sqlcmd

if ! docker info >/dev/null 2>&1; then
  echo "No container runtime is running. Start one first (for example: colima start --cpu 2 --memory 4)." >&2
  exit 1
fi

load_password() {
  if [ ! -f "$ENV_FILE" ]; then
    # A random password for a database that only listens on 127.0.0.1.
    echo "MSSQL_SA_PASSWORD=Aa1$(openssl rand -hex 16)" > "$ENV_FILE"
    chmod 600 "$ENV_FILE"
  fi
  # shellcheck disable=SC1090
  source "$ENV_FILE"
}

start_container() {  # name, then the full `docker run` arguments
  local name=$1; shift
  if docker ps --format '{{.Names}}' | grep -qx "$name"; then
    return
  elif docker ps -a --format '{{.Names}}' | grep -qx "$name"; then
    docker start "$name" >/dev/null
  else
    docker run --name "$name" -d "$@" >/dev/null
  fi
}

case "${1:-up}" in
  up)
    load_password
    start_container "$SQL_NAME" \
      -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$MSSQL_SA_PASSWORD" \
      -p 127.0.0.1:1433:1433 -v ordertracker-sql-data:/var/opt/mssql "$SQL_IMAGE"
    start_container "$BLOB_NAME" \
      -p 127.0.0.1:10000:10000 -v ordertracker-azurite-data:/data "$BLOB_IMAGE" \
      azurite-blob --blobHost 0.0.0.0 --location /data

    echo -n "Waiting for the database engine"
    for _ in $(seq 1 60); do
      if docker exec "$SQL_NAME" $SQLCMD -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -Q "SELECT 1" >/dev/null 2>&1; then
        ready=1; break
      fi
      echo -n "."; sleep 2
    done
    echo
    if [ -z "${ready:-}" ]; then
      echo "The database did not come up. See: docker logs $SQL_NAME" >&2
      exit 1
    fi

    # Like Azure SQL Database, the engine has no USE: create the database from master.
    docker exec "$SQL_NAME" $SQLCMD -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b \
      -Q "IF NOT EXISTS (SELECT 1 FROM sys.databases WHERE name = N'$DB_NAME') CREATE DATABASE [$DB_NAME];"

    # The API reads its connection string from .NET user secrets, so the password
    # never lands in a tracked file.
    dotnet user-secrets set "ConnectionStrings:DefaultConnection" \
      "Server=localhost,1433;Database=$DB_NAME;User Id=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=true" \
      --project "$ROOT/InventoryOrderTracker.Api" >/dev/null

    echo "SQL:   localhost,1433  database $DB_NAME  (connection string saved to user secrets)"
    echo "Blobs: http://127.0.0.1:10000/devstoreaccount1  (Azurite)"
    ;;
  down)
    docker stop -t 30 "$SQL_NAME" "$BLOB_NAME" >/dev/null 2>&1 || true
    echo "Stopped. Data is kept; run 'up' to continue."
    ;;
  reset)
    docker rm -f "$SQL_NAME" "$BLOB_NAME" >/dev/null 2>&1 || true
    docker volume rm ordertracker-sql-data ordertracker-azurite-data >/dev/null 2>&1 || true
    echo "Removed the containers and their data."
    ;;
  sql)
    load_password
    docker exec -it "$SQL_NAME" $SQLCMD -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -d "$DB_NAME"
    ;;
  *)
    echo "Usage: $0 {up|down|reset|sql}" >&2
    exit 1
    ;;
esac
