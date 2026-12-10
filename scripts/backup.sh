#!/usr/bin/env bash
# Back up a METASPATIAL database from the compose "postgres" service to a compressed custom-format dump.
#   scripts/backup.sh [database] [output-dir]      defaults: metaspatial, ./backups
# Restore with scripts/restore.sh. Keep dumps somewhere other than this machine: they contain all business records.
set -euo pipefail
cd "$(dirname "$0")/.."

db="${1:-metaspatial}"
out_dir="${2:-backups}"
mkdir -p "$out_dir"
file="$out_dir/${db}-$(date -u +%Y%m%dT%H%M%SZ).dump"

docker compose exec -T postgres pg_dump -U metaspatial -d "$db" --format=custom --no-owner --no-privileges > "$file.partial"
# Prove the dump is readable before calling it a backup.
docker compose exec -T postgres pg_restore --list < "$file.partial" > /dev/null
mv "$file.partial" "$file"
echo "Backed up $db to $file ($(wc -c < "$file") bytes)"
