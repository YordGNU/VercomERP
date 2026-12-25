# Plan de salida a producción — Enero 2027

Diagnóstico y plan para pasar del estado actual (VM de pruebas con
`vercom-erp:2.1.10`, BD demo) a operación real. Ordenado por riesgo:
primero lo que puede perder datos o dinero; la UI al final, porque un
defecto visual no detiene la operación y sí consume el tiempo más escaso.

## 1. Foto actual (evidencia, dic-2026)

| Área | Estado |
|---|---|
| Infra | 1 VM/LXC, 8 contenedores healthy, disco 19%, RAM holgada, monitoreo 3 sem. |
| Datos | 1 entidad, 3 usuarios, 6 productos demo, 395 uds; 640 facturas POS de pruebas; ERP comercial 0 facturas |
| POS (API+Android+web) | endurecido: idempotencia, bloques, cierre conciliado, 161 pruebas |
| Producción (manufactura) | 84% funcional estimado propio; cobertura de pruebas del módulo ~10–13% |
| Respaldos | **ninguno** (sin .bak, sin cron) |
| Credenciales | `sa` con clave débil reutilizada en compose/scripts |
| Parámetros QR | dummy (no cobrables) |
| UI web | ~65 módulos de vistas, layout Tabler; defectos de iconos/responsivo reportados por el usuario sin inventario |

## 2. Fase 0 — Protección (antes de tocar nada más) · 1–2 días

**Objetivo:** que ningún fallo posterior pueda perder datos.

1. Respaldo diario de la BD en la VM (`BACKUP DATABASE` a `/var/opt/mssql/backup`
   dentro del volumen) + copia **fuera de la VM** (PC y/o repo de artefactos),
   retención 14 días, rotación.
2. **Prueba de restauración** en contenedor desechable: restaurar el último
   respaldo y ejecutar conteos de sanidad. Sin esta prueba, el respaldo no existe.
3. Respaldo del volumen de uploads y de `/opt/vercom` (compose, nginx, `.env`).
4. Documento `RUNBOOK.md` de una página: arrancar/parar la VM, reiniciar la app,
   restaurar un respaldo, rotar certificados, a quién llamar. Guardado en el repo.
5. Rotar la clave de `sa` y sacarla de compose/scripts versionados (secrets en
   `/opt/vercom/secrets`, fuera del repo). Cambiar la clave de `master`.

**Cierre:** existe un respaldo de hoy restaurado con éxito en un contenedor
efímero y el runbook está en el repo.

> **Estado (2026-12-25):** ✅ respaldo de emergencia creado y copiado fuera de
> la VM (PC, SHA-256 coincidente), ✅ cron diario 03:00 con retención de 14
> días, ✅ **restauración probada** en contenedor desechable (conteos
> idénticos a producción: 640 facturas POS, 6 productos), ✅ runbook en el
> repo. Detalle de implementación: el contenedor de SQL no puede escribir en
> `/var/opt/mssql/backup` ni rutas nuevas (usuario no-root); el script escribe
> en `/var/opt/mssql/data/` y copia con `docker cp` a `/opt/vercom/backups/`;
> al restaurar hay que dar dueño `mssql:mssql` al `.bak` copiado. Pendiente
> solo la rotación de claves (clave de `sa` y de `master`), que recrea
> contenedores y se programa con ventana de mantenimiento.

> **Actualización (2026-12-25):** ✅ rotación de claves ejecutada y verificada
> (login POS con la clave nueva = 200, con la vieja = 401; servicio `healthy`).
> Incidente durante el proceso, resuelto con el respaldo probado: la primera
> `ALTER LOGIN` no llegó a ejecutarse antes de recrear los contenedores con el
> `.env` ya nuevo, y el volumen quedó con una clave de `sa` que ningún valor
> conocido reproducía (las claves con `$`/`!` además se degradan al pasar por
> la interpolación de compose y la expansión de historial de bash). Se
> recuperó restaurando el respaldo verificado en un volumen nuevo
> (`vercom_recovery-data`, declarado en el compose de la VM) y alineando la
> clave mediante `ALTER LOGIN` verificado antes de recrear. Claves nuevas
> fuera del repo en `C:\Users\Usuario\.vercom\rotacion-20261225-claves.txt`;
> `.env` previo respaldado en la VM (`.env.bak-pre-rotacion`). **Lecciones:**
> (1) rotar siempre en este orden: `ALTER LOGIN` primero, verificar login,
> `.env` después, recrear al final; (2) las claves de servicio no deben llevar
> `$` ni `!` sin escapar en compose/bash; (3) el volumen anterior
> (`vercom-mssql-data`) queda huérfano en la VM: no borrar hasta confirmar
> unos días de operación estable.

## 3. Fase 1 — Datos de producción (BD limpia) · 2–4 días

**Objetivo:** operar sobre datos reales, no sobre la demo.

1. Corte: exportar la BD actual como `demo-20261225.bak` (histórico de pruebas)
   y crear la BD de producción desde el esquema + seeds (sin facturas de prueba).
2. Carga real: entidad/sucursales, almacenes, catálogo completo (con precios de
   lista vigentes), clientes (incluido Consumidor Final), cuentas contables.
3. Inventario inicial contado físicamente y cargado como recepción inicial;
   existencias y costos promedio resultantes verificados contra el conteo.
4. Numeración: consecutivos en cero, bloques POS asignados por dispositivo
   (serie y rango acordados), parámetro `POS_SERIE` fijado.
5. Parámetros POS reales: `POS_TARJETA_TRANSFERMOVIL`,
   `POS_TELEFONO_TRANSFERMOVIL`, `POS_COMERCIO_ENZONA`, `POS_CONCEPTO_QR`,
   `POS_PERMITE_SOBREGIRO` según política del negocio.
6. Usuarios reales con roles (cajero POS mínimo: vender/consultar/cerrar_caja),
   sin permisos de más; `aplicar_descuento` solo a quien corresponda.

**Cierre:** BD de producción con conteos firmados por el responsable y un
turno POS real de prueba (apertura→venta→cierre) cuadrado contra el arqueo.

> **Avanzo (2026-12-25):** ✅ maestras reales migradas desde la copia local
> (SQL Server de este PC) a la VM con `bcp` nativo y verificación fila a fila:
> entidad (actualizada in-place con razón social/NIT reales, misma PK
> semilla), 22 sucursales, 14 almacenes, 51 cargos, 67 empleados, 115
> clientes, 53 proveedores, 51 contratos y unidades fusionadas por código
> (28; la semilla manda en los ids que ya existían). La estructura demo
> (facturas, asientos, sesiones de prueba) quedó intacta: la migración fue
> solo de maestras, sin borrar nada referenciado. Pendiente de esta fase:
> plan de cuentas (0 en la copia local), catálogo con precios (0), inventario
> inicial contado (0), caja/dispositivo/bloques en cero y usuarios reales con
> roles — ninguno de esos datos existe aún en origen; hay que crearlos.

## 4. Fase 2 — Endurecimiento backend (lo que falta del lado servidor) · 3–6 días

1. **Cobertura donde duele:** el CI actual omite los `DbFact` sin SQL Server.
   Añadir un job de CI con service container SQL Server (mismo patrón que el de
   desarrollo) para que las 161 pruebas corran siempre, no solo cuando alguien
   recuerda correrlas en local.
2. **Manufactura real o fuera de alcance:** si enero incluye producción, una
   orden completa real (ficha→BOM→consumo→terminación→asientos) supervisada
   por contabilidad, con los costos reales; si no, declarar producción fuera
   del alcance del arranque y bloquear los menús.
3. **Salud de operaciones:** alerta simple (correo/Telegram) cuando
   `pos_venta_pendiente` tenga ERROR > 0 o el corazón del terminalweb/Android
   lleve > 1 h sin reportar; hoy eso se ve solo entrando a mirar.
4. **Limpieza de higiene:** descartar las 4 filas `ERROR` de pruebas
   (S6/caos) en la BD que sobreviva, retirar el tar de 216 MB del repo,
   fijar la rama única (master, con develop sincronizada).
5. **Red:** ruta fija y estable hacia la VM para las cajas (evitar el AP
   cliente que aísla estaciones); si cambia la IP, regenerar certificado y
   PEM del APK en el mismo cambio.

**Cierre:** CI ejecuta la suite completa; alerta de errores POS probada
forzando un ERROR controlado; ruta de red documentada.

## 5. Fase 3 — UI: inventario de defectos (iconos, responsivo, estructura) · 2–3 días

**Objetivo:** convertir «se ve mal» en una lista cerrada y medible.

1. **Auditoría visual sistemática** con Playwright (Edge headless ya instalado
   en este PC): recorrer los ~65 módulos como `master` a 1920px y 768px,
   capturando: iconos rotos (clases Tabler inexistentes/`ti-` huérfanas,
   `<i>` sin renderizar), desbordes horizontales, tablas sin scroll,
   modales que se salen, zoom roto, textos truncados, botones fuera del área
   visible, y la página del POS web en ambos anchos.
2. Salida: capturas + tabla `módulo | defecto | severidad | archivo`,
   priorizada (rompe tarea > molesta > cosmético).
3. **Correcciones estructurales comunes:** meta viewport único y correcto en
   el layout, una sola fuente de iconos (Tabler) con su CSS cargado una vez,
   utilidades de ancho (`table-responsive` en todas las tablas de datos),
   alturas de modales con scroll interno, y revisión de `ux.css`/
   `pos-terminal.css` huérfanos que ya no se usan.
4. **Terminal POS web** (el que usa el cajero): rejilla de productos usable a
   768px, panel de pago sin scroll horizontal, diálogo QR legible, foco
   visible en campos (el descuento ya no pierde el campo al teclear).

**Cierre:** inventario con capturas antes/después; cero desbordes
horizontales en los módulos críticos (Dashboard, Comercial, Inventario,
POS, Caja) a ambos anchos.

## 6. Fase 4 — Corrección UI y pulido · 4–8 días (según inventario)

1. Correcciones por módulo en orden de severidad, cada una con su captura.
2. Componentes repetidos (tablas de datos, barras de acciones, badges de
   estado) unificados en parciales para que el arreglo no haya que repetirlo
   en 65 vistas.
3. Accesibilidad mínima: `label for=` en formularios críticos, foco visible,
   contraste de badges de estado, `aria-label` en botones solo-icono.
4. Regresión: el mismo recorrido Playwright de la fase 3 en verde.

**Cierre:** recorrido completo sin defectos de severidad alta/media;
capturas antes/después archivadas con el plan.

## 7. Fase 5 — Ensayo de salida (soft opening) · 3–5 días

1. Una caja real (Android o web) operando un día completo de prueba:
   apertura con fondo contado, ventas toda la jornada, arqueo y cierre;
   el servidor cuadra al centavo contra el arqueo físico.
2. Corte de red a mitad de jornada: ventas offline suben solas al volver,
   sin ERROR que requiera al operador.
3. Un error forzado (p. ej. venta fuera de rango) llega al panel de
   pendientes con su motivo y la alerta del punto 4.3 suena.
4. Restauración de un respaldo de producción en la VM de pruebas, cronometrada.

**Cierre:** ensayo firmado: cuadra arqueo, sin pérdida en el corte de red,
restauración < 30 min. A partir de ahí, apertura real.

## 8. Riesgos residuales a aceptar por escrito

- Una sola VM: el respaldo fuera de la VM mitiga pérdida de datos, no el
  tiempo de caída. Si enero no tolera > 1 h de parada, hace falta segunda VM.
- Certificado autofirmado anclado en el APK: cualquier cambio de IP/host
  exige recompilar la app. Documentado, no resuelto por diseño.
- Sin impresora térmica: el ticket sale por el spooler; si la caja lo necesita
  en físico inmediato, ESC/POS pasa de «pausa» a bloqueante.
- Manufactura al 84% sin corrida real: no prometer producción en enero sin la
  validación de la fase 2.2.

## 9. Estimación total

Fases 0–2 (protección, datos, backend mínimo): **~1 semana** de trabajo.
Fase 3–4 (UI): **~1–2 semanas** según el inventario. Fase 5: días de ensayo
con el negocio disponible. El orden importa más que la velocidad: sin la
fase 0, cualquier otra cosa se apoya en datos que se pueden perder.
