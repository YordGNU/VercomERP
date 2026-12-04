#!/usr/bin/env bash
# ============================================================
# VERCOMERP - Inicializacion de la BD en el contenedor Linux
#   Uso: bash scripts/init-db.sh [--force]
#   Aplica sql/init-docker.sql (schema) y sql/seed-docker.sql (datos demo/POS).
# ============================================================
set -euo pipefail
cd /opt/vercom

FORCE=false
[ "${1:-}" = "--force" ] && FORCE=true

set -a
# shellcheck disable=SC1091
. ./.env
set +a
# El .env puede venir con CRLF desde Windows: el \r rompe la contrasena de sa.
MSSQL_SA_PASSWORD="${MSSQL_SA_PASSWORD%$'\r'}"
: "${MSSQL_SA_PASSWORD:?falta MSSQL_SA_PASSWORD en .env}"

SQLCMD=/opt/mssql-tools18/bin/sqlcmd
DB=VERCOMERP

sql() { # $1=archivo $2=base
    local f="$1" db="${2:-master}" name
    name="_$(basename "$f")"
    docker cp "$f" "vercom-db:/tmp/$name"
    docker exec vercom-db "$SQLCMD" -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" \
        -d "$db" -b -i "/tmp/$name"
}

query() { # $1=consulta
    docker exec vercom-db "$SQLCMD" -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" \
        -d "$DB" -h -1 -W -s "|" -Q "SET NOCOUNT ON; $1" 2>/dev/null \
        | grep -vE '^[[:space:]]*$|^-+$'
}

echo "> Esperando vercom-db healthy..."
STATUS=unknown
for _ in $(seq 1 60); do
    STATUS=$(docker inspect vercom-db --format '{{.State.Health.Status}}' 2>/dev/null || echo unknown)
    [ "$STATUS" = "healthy" ] && break
    sleep 5
done
[ "$STATUS" = "healthy" ] || { echo "   XX la BD no llego a healthy"; exit 1; }
echo "   OK vercom-db healthy"

if [ "$FORCE" = true ]; then
    echo "> --force: eliminando $DB"
    docker exec vercom-db "$SQLCMD" -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d master -Q \
        "IF DB_ID('$DB') IS NOT NULL BEGIN ALTER DATABASE [$DB] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$DB]; END"
else
    # Si el schema ya esta aplicado no se vuelve a ejecutar (init-docker.sql crea la BD).
    YA=$(docker exec vercom-db "$SQLCMD" -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d "$DB" -h -1 -W \
        -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.schemas WHERE name='comercial'" 2>/dev/null | tr -d '[:space:]')
    if [ "${YA:-0}" -ge 1 ] 2>/dev/null; then
        echo "   OK schema ya aplicado en $DB (usar --force para recrear)"
        exit 0
    fi
fi

echo "> Aplicando sql/init-docker.sql (schema)"
sql sql/init-docker.sql master
echo "   OK schema aplicado"

echo "> Aplicando sql/seed-docker.sql (datos demo + POS)"
sql sql/seed-docker.sql "$DB"
echo "   OK seed aplicado"

TABLAS=$(query "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE='BASE TABLE'" | tr -d '[:space:]')
echo "> Tablas en $DB: $TABLAS"
[ "${TABLAS:-0}" -ge 30 ] || { echo "   !! menos de 30 tablas, revisar schema"; exit 1; }

echo "> Consecutivos y dispositivos POS:"
query "SELECT 'consecutivo ' + tipo_documento + '|' + serie + '|' + CAST(ultimo_numero AS VARCHAR) FROM nucleo.consecutivo" || true
query "SELECT 'dispositivo ' + codigo + '|' + CAST(id AS VARCHAR(36)) FROM integracion.dispositivo_pos" || true

echo "   OK base de datos lista"
