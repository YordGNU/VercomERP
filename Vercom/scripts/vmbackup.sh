#!/bin/bash
# Respaldo diario de VercomERP en la VM (Fase 0 del plan de salida).
# Lo ejecuta cron a las 03:00 (ver Docs/RUNBOOK.md). La clave de sa se lee de
# /opt/vercom/.env (MSSQL_SA_PASSWORD); nunca debe quedar literal en el repo.
set -u

ENV_FILE=${ENV_FILE:-/opt/vercom/.env}
SA_PASS=$(grep -E '^MSSQL_SA_PASSWORD=' "$ENV_FILE" | tail -1 | cut -d= -f2-)
if [ -z "$SA_PASS" ]; then echo "sin MSSQL_SA_PASSWORD en $ENV_FILE" >&2; exit 1; fi

SQL() { docker exec vercom-db /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$SA_PASS" -C -d VercomERP "$@"; }
# Nota: bcp contra esta instancia lleva siempre -u (certificado autofirmado).

mkdir -p /opt/vercom/backups
FECHA=$(date +%Y%m%d-%H%M)
DEST="/var/opt/mssql/data/vercomemergencia-$FECHA.bak"
echo "== backup BD -> $DEST"
SQL -b -Q "BACKUP DATABASE VercomERP TO DISK='$DEST' WITH FORMAT, INIT, COMPRESSION, NAME='respaldo diario'" || exit 1

echo "== copia fuera del contenedor de BD"
docker cp vercom-db:"$DEST" /opt/vercom/backups/
ls -lh /opt/vercom/backups/

echo "== config y uploads"
tar czf "/opt/vercom/backups/config-$(date +%Y%m%d).tar.gz" -C /opt/vercom \
  docker-compose.yml docker-compose.prod.yml docker-compose.monitoring.yml .env nginx monitoring 2>/dev/null
docker run --rm -v vercom_uploads-data:/data:ro -v /opt/vercom/backups:/backup alpine \
  tar czf "/backup/uploads-$(date +%Y%m%d).tar.gz" -C /data . 2>/dev/null || echo "uploads: no se pudo tar (volumen vacio o sin alpine)"
ls -lh /opt/vercom/backups/

echo "== retencion: ultimos 14 dias de .bak"
find /opt/vercom/backups -name 'vercomemergencia-*.bak' -mtime +14 -delete
docker exec vercom-db find /var/opt/mssql/data -name 'vercomemergencia-*.bak' -mtime +14 -delete 2>/dev/null
echo "hecho: $(date -Is)"
