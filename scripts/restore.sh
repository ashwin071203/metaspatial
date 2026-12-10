#!/usr/bin/env bash
# Restore a dump made by scripts/backup.sh into a database of the compose "postgres" service.
#   scripts/restore.sh <dump-file> [database] [--yes]
# Everything currently in the target database is replaced. Stop the API first so nothing writes during the restore.
set -euo pipefail
cd "$(dirname "$0")/.."

file="${1:?Usage: scripts/restore.sh <dump-file> [database] [--yes]}"
db="${2:-metaspatial}"
[ -f "$file" ] || { echo "No such file: $file" >&2; exit 1; }
docker compose exec -T postgres pg_restore --list < "$file" > /dev/null || { echo "$file is not a pg_dump custom-format file" >&2; exit 1; }

if [ "${3:-}" != "--yes" ]; then
  read -r -p "Replace ALL data in database '$db' with $file? Type the database name to continue: " answer
  [ "$answer" = "$db" ] || { echo "Cancelled."; exit 1; }
fi

docker compose exec -T postgres psql -U metaspatial -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$db'" | grep -qx 1 \
  || docker compose exec -T postgres createdb -U metaspatial "$db"
docker compose exec -T postgres pg_restore -U metaspatial -d "$db" --clean --if-exists --no-owner --no-privileges --single-transaction < "$file"
echo "Restored $file into $db. Start the API; it applies any newer migrations if Database__MigrateOnStartup is on."
