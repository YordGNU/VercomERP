# Auditoría UI — Fase 3 (dic-2026)

Método: recorrido por código sobre las 279 vistas + medición en navegador
(Playwright/Edge) donde fue posible. Quedan pendientes las capturas
visual por módulo: el antivirus de este PC (Kaspersky) intercepta el
dominio de la VM por el certificado autofirmado y el navegador no llega a
la página (curl sí: HTML, CSS y fuente Tabler responden 200). Las métricas
de login (iconos a 0 px y desborde a 390 px) sí se midieron antes del
bloqueo y ya están corregidas en la 2.1.11.

## Hallazgos

### H1 · Tablas sin contenedor responsive (estructural, masivo)
134 tablas en las vistas; **62 archivos** enlazan tablas sin ningún
`table-responsive` en el mismo archivo. Aunque varias se salvan porque
DataTables envuelve la tabla, las que no usan DataTables (detalles,
listados simples, reportes) desbordan en pantallas estrechas. Es el
defecto de responsividad dominante del sistema.

### H2 · Iconos inexistentes en la fuente (puntual, visible)
De 279 clases `ti-*` usadas, **7 no existen** en Tabler 3.35:
`ti-title` (TopBar), `ti-entidad` y `ti-empresa` (Entidad/Index),
`ti-file-contract` y un `ti-file-` truncado (ContratoEconomico),
`ti-users-off` y `ti-spin` (Dashboard). Se ven como huecos o caracteres
extraños junto a título/botones.

### H3 · Anchos fijos peligrosos
`width`/`min-width` ≥ 400 px inline en vistas: Feedback (400),
Importación (560), Notificación (420), Nomina/PaySlip (800),
Reports/FinancialReport (800), Dashboard (240). En móvil garantizan
scroll horizontal o recorte.

### H4 · CSS/JS duplicado o huérfano
- `login.style.css`: **0 referencias**. Muerto.
- `logoanimate.css` + `animate.css`: solo los usaban las viejas páginas
  de auth; ya nadie los enlaza tras la unificación en `_LayoutAuth`
  (verificar y retirar).
- SweetAlert2 se carga dos veces en `_Layout` (script en el `<head>` y
  CSS al final del bloque de estilos).
- Patrones de tabla repetidos en ~62 vistas sin parcial común: cada
  corrección de H1 hay que hacerla archivo a archivo si no se unifica.

### H5 · Sin vista de «registro»
El alta de usuarios es el CRUD interno (Usuario/Create con el layout
principal). No hay página pública de registro estilo plantilla; si se
esperaba, es funcionalidad nueva, no un defecto visual.

### H6 · Accesibilidad desigual
Lo bueno está en auth (labels, foco, aria). En el resto: botones
solo-icono sin `aria-label` en varias toolbars, tablas sin `<caption>`,
y contraste de badges dependiente solo del color.

## Severidad y orden de corrección (Fase 4)

| # | Defecto | Alcance | Corrección |
|---|---|---|---|
| H1 | Tablas sin scroll | 62 archivos | Envolver cada tabla de datos en `.table-responsive` (o parcial único `_TablaDatos`) — mecánico, verificable por grep + recorrido móvil |
| H2 | 7 iconos inexistentes | 5 archivos | Sustituir por clases reales de Tabler 3.35 |
| H3 | Anchos fijos ≥400px | 6 vistas | `max-width:100%` + `w-100`/`style="max-width:Xpx"` según caso |
| H4 | CSS/JS huérfano/duplicado | layout + wwwroot | Retirar `login.style.css`, deduplicar SweetAlert2, revisar `animate/logoanimate` |
| H6 | aria en botones icono | toolbars | `aria-label` en acciones de tabla/toolbars principales |

## Verificación de la Fase 4
Mismo recorrido Playwright (1920/390) sobre los módulos críticos
(Dashboard, Comercial, Inventario, POS, Caja, Empleado, Producto):
cero desborde horizontal, cero iconos a 0 px, cero tablas sin
contenedor. Requiere ejecutar el navegador en una máquina sin el AV
interceptando el dominio, o con el certificado confiado en el almacén
del sistema.
