# RUNBOOK — VercomERP en la VM (operación mínima)

> Página única de operación. La VM vive en el host Proxmox
> (`172.148.54.77` / `192.168.5.10`), LXC `vercomerp` (105), IP de servicio
> `172.148.54.36`. Acceso SSH: `root@172.148.54.36` con la llave
> `~/.ssh/vercom_vm` (en el PC del administrador).

## 1. La VM no responde

1. Desde este PC: `ping 172.148.54.36`. Sin respuesta → al host Proxmox.
2. En el host (misma llave): `pct status 105`.
3. Si está detenido: `pct start 105`. Al arrancar conserva la IP `.36`.
4. Verificar: `curl -k https://172.148.54.36/health` → `200`, y en la VM
   `docker ps` con `vercom-app`/`vercom-db` en `healthy`.

## 2. Reiniciar la aplicación (sin tocar la BD)

```bash
cd /opt/vercom
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d --no-deps vercom-app
docker restart vercom-nginx
```

## 3. Respaldos

- Script: `/opt/vercom/scripts/vmbackup.sh` (en el repo:
  `Vercom/scripts/vmbackup.sh`), cron diario 03:00, retención 14 días.
- Salida: `/opt/vercom/backups/` en la VM (`.bak` + `config-*.tar.gz` +
  `uploads-*.tar.gz`) y copia fuera de la VM en el PC
  (`C:\Users\Usuario\.vercom\backups\`).
- Verificar: `tail /opt/vercom/backups/backup.log` y que el `.bak` de hoy exista.

## 4. Restaurar la BD (desastre)

1. Detener la app: `docker stop vercom-app`.
2. Copiar el `.bak` elegido dentro del contenedor de BD
   (`docker cp` a `/var/opt/mssql/backup/`).
3. Restaurar (ajustar nombres lógicos a los del respaldo):
   `RESTORE DATABASE VercomERP FROM DISK='/var/opt/mssql/backup/<archivo>.bak'
   WITH REPLACE, MOVE 'VERCOMERP' TO '/var/opt/mssql/data/VERCOMERP.mdf',
   MOVE 'VERCOMERP_log' TO '/var/opt/mssql/data/VERCOMERP_log.ldf'`.
4. Arrancar la app (paso 2) y verificar `/health` + login.

La restauración se prueba periódicamente en un contenedor desechable
(`vercom-restore-test`): si no se ha probado en el último mes, probarla.

## 5. Claves y secretos

- La clave de `sa` vive en `/opt/vercom/.env` (`MSSQL_SA_PASSWORD`), fuera del repo.
- Para rotarla: cambiarla en el `.env`, `ALTER LOGIN sa` con la nueva clave
  dentro del contenedor, y recrear `vercom-db` y `vercom-app`.
- El certificado nginx está en `/opt/vercom/nginx/certs/`; el APK Android
  ancla ese PEM: si cambia la IP/host del servidor, regenerar certificado,
  reemplazar el PEM en la app y recompilar.

## 6. Primera respuesta ante un fallo del POS

1. Panel «Ventas pendientes» del terminal web o `GET /api/pos/sincronizacion/pendientes`:
   los `ERROR` traen el motivo del servidor.
2. Token caducado (60 min): el terminal renueva solo; si un terminal devuelve
   al login, es el comportamiento esperado.
3. Sin ruta terminal→VM: confirmar la Wi-Fi de la caja (`AP-LUIS`) con ping
   desde el teléfono (`adb shell ping -c 3 172.148.54.36`).

## 7. Contactos y notas

- Desarrollo y memoria del proyecto: `AGENTS.md` de ambos repos.
- Plan de salida: `Docs/PLAN-SALIDA-ENERO-2027.md`.
