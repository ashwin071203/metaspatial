# Restore a dump made by scripts\backup.ps1 (or backup.sh) into a database of the compose "postgres" service.
#   scripts\restore.ps1 -File backups\metaspatial-....dump [-Database metaspatial] [-Yes]
# Everything currently in the target database is replaced. Stop the API first so nothing writes during the restore.
param([Parameter(Mandatory)][string]$File, [string]$Database = 'metaspatial', [switch]$Yes)
$ErrorActionPreference = 'Stop'
$File = (Resolve-Path $File).Path
Set-Location (Join-Path $PSScriptRoot '..')
$container = (docker compose ps -q postgres).Trim()
if (-not $container) { throw 'The postgres service is not running (docker compose up -d).' }

docker cp $File "${container}:/tmp/restore.dump"
try {
    docker compose exec -T postgres pg_restore --list /tmp/restore.dump | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$File is not a pg_dump custom-format file" }
    if (-not $Yes) {
        $answer = Read-Host "Replace ALL data in database '$Database' with $File? Type the database name to continue"
        if ($answer -ne $Database) { Write-Output 'Cancelled.'; exit 1 }
    }
    $exists = docker compose exec -T postgres psql -U metaspatial -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$Database'"
    if ("$exists".Trim() -ne '1') { docker compose exec -T postgres createdb -U metaspatial $Database }
    docker compose exec -T postgres pg_restore -U metaspatial -d $Database --clean --if-exists --no-owner --no-privileges --single-transaction /tmp/restore.dump
    if ($LASTEXITCODE -ne 0) { throw "pg_restore failed ($LASTEXITCODE)" }
    Write-Output "Restored $File into $Database. Start the API; it applies any newer migrations if Database__MigrateOnStartup is on."
}
finally { docker compose exec -T postgres rm -f /tmp/restore.dump | Out-Null }
