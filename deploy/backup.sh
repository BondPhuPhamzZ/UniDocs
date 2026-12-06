#!/bin/sh
# Usage: backup.sh <backup directory>. Needs COMPOSE_FILE and COMPOSE_ENV_FILES.
# The result contains personal data and the signing keys. Keep it private and copy it to another machine.
set -eu
umask 077
root="${1:?Usage: backup.sh <backup directory>}"
target="$root/$(date +%Y%m%d-%H%M%S)"
mkdir -p "$target"

# The database first: a file uploaded in between is then only an extra file, never a missing one.
docker compose exec -T db /opt/mssql-tools18/bin/sqlcmd -C -b -S localhost -U sa -i /unidocs/backup.sql
docker compose cp db:/var/opt/mssql/data/UniDocs.bak "$target/UniDocs.bak"
docker compose exec -T app tar -C /var/lib/unidocs -cf - documents keys > "$target/files.tar"
(cd "$target" && sha256sum UniDocs.bak files.tar > SHA256SUMS)

# Reached only after a complete backup.
find "$root" -mindepth 1 -maxdepth 1 -type d -name '20[0-9]*-[0-9]*' -mtime +14 -exec rm -rf {} +
echo "Backup written to $target"
