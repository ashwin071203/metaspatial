# Back up a METASPATIAL database from the compose "postgres" service to a compressed custom-format dump.
#   scripts\backup.ps1 [-Database metaspatial] [-OutDir backups]
# Restore with scripts\restore.ps1. Keep dumps somewhere other than this machine: they contain all business records.
param([string]$Database = 'metaspatial', [string]$OutDir = 'backups')
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

New-Item -ItemType Directory -Force $OutDir | Out-Null
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ')
$file = Join-Path (Resolve-Path $OutDir) "$Database-$stamp.dump"
$container = (docker compose ps -q postgres).Trim()
if (-not $container) { throw 'The postgres service is not running (docker compose up -d).' }

# Dump inside the container and copy the file out: PowerShell pipes would corrupt binary output.
docker compose exec -T postgres pg_dump -U metaspatial -d $Database --format=custom --no-owner --no-privileges -f /tmp/backup.dump
if ($LASTEXITCODE -ne 0) { throw "pg_dump failed ($LASTEXITCODE)" }
docker compose exec -T postgres pg_restore --list /tmp/backup.dump | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'The dump is not readable' }
docker cp "${container}:/tmp/backup.dump" $file
docker compose exec -T postgres rm -f /tmp/backup.dump
Write-Output "Backed up $Database to $file ($((Get-Item $file).Length) bytes)"
