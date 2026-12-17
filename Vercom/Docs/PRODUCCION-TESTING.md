# Producción: pruebas y configuración

## Avance funcional estimado

**Estimación al 2026-12-17: 84% funcional.** Es una evaluación de requisitos y flujos implementados, no la cobertura de pruebas. Se ponderan los requisitos RF-40 a RF-43 del plan (80% del total) y los flujos complementarios del módulo (20%).

| Área evaluada | Peso | Cumplimiento | Evidencia y límite principal |
|---|---:|---:|---|
| RF-40: fichas de costo | 20% | 85% | Versionado, aprobación y generación desde BOM están implementados. Los importes deben validarse contra datos operativos reales. |
| RF-41: BOM y órdenes | 25% | 92% | 15 pruebas SQL validan ciclo de consumo, cierre, stock, reversión, cancelación y generación parcial desde plan. Falta ejecutar la misma reconciliación en entornos adicionales. |
| RF-42: integración contable | 25% | 78% | Los ciclos integrales SQL verifican asientos cuadrados, WIP y reversión. Falta certificar parámetros contables de todas las entidades y escenarios fiscales especiales. |
| RF-43: desviaciones | 15% | 82% | Las pruebas SQL verifican desviaciones MP/MO/GIF y su reversión. Falta reconciliación contable periódica con datos operativos reales. |
| Flujos complementarios (planes, mermas, mantenimiento) | 15% | 82% | Hay planes con renglones, generación de órdenes, mermas, mantenimiento contabilizado y pruebas de integración. Falta probar costos de mantenimiento en la entidad real y merma vinculada a una OP en todos los escenarios. |

La ponderación equivale a: $20\%\times85\% + 25\%\times92\% + 25\%\times78\% + 15\%\times82\% + 15\%\times82\% = 84.1\%$, redondeado a **84%**. Es una estimación revisable, no una certificación MFP.

### Pendientes para acercarse al 100%

- Ejecutar validación contable periódica por entidad con balances, asientos de conversión y reversión.
- Certificar en ambiente real las subcuentas de MO/GIF y mantenimiento.
- Reconciliar costos reales de MP, MO y GIF contra nómina y movimiento de materias primas.
- Mantener y ampliar las pruebas SQL de producción, merma, mantenimiento y generación parcial desde plan.

**Cobertura automatizada medida, métrica separada:** `ProductionService.cs` 13,19% de líneas (89/675); servicio y controladores principales de Producción 9,75% (89/913). La suite completa actual contiene 126 pruebas aprobadas; dentro de ella existen 15 pruebas de integración de Producción. Las transacciones contables reales siguen requiriendo SQL Server.

## Ejecutar pruebas

Desde la raíz del repositorio:

```powershell
dotnet test Vercom.Tests/Vercom.Tests.csproj
```

Para ejecutar solo las pruebas unitarias del servicio de producción, no se necesita SQL Server:

```powershell
dotnet test Vercom.Tests/Vercom.Tests.csproj --filter "FullyQualifiedName~ProductionServiceTests"
```

`ProductionServiceTests` cubre rechazos de reglas de negocio para BOM vacía o con cantidades inválidas, costos negativos, períodos inválidos, costos de mantenimiento negativos y aprobación de planes sin productos. Usa EF Core InMemory; no acredita el comportamiento de transacciones ni los asientos contra SQL Server.

## Pruebas de integración

Los tests decorados con `DbFact` usan SQL Server. La conexión se obtiene en este orden:

1. Variable de entorno `VERCOM_TEST_CONNECTION`.
2. `ConnectionStrings:DefaultConnection` de `Vercom/appsettings.json`.

Ejemplo en PowerShell para la sesión actual:

```powershell
$env:VERCOM_TEST_CONNECTION = "Server=localhost;Database=VERCOMERP;User Id=sa;Password=<password>;TrustServerCertificate=True;MultipleActiveResultSets=true"
dotnet test Vercom.Tests/Vercom.Tests.csproj
```

No guardes credenciales de prueba en el repositorio. Los tests de integración hacen rollback de sus transacciones, pero usan una base con el esquema y datos semilla requeridos por los fixtures. Ejecútalos contra una base dedicada de pruebas, no contra producción.

La CI ejecuta `dotnet test` sin SQL Server; por ello ejecuta las pruebas unitarias y muestra como omitidas las pruebas `DbFact` que necesitan el motor. La ejecución local verificada en esta sesión fue 126/126 pruebas aprobadas en Release.

## Preparación contable de Producción

El costo de conversión al terminar una orden se transfiere de las cuentas de gasto a WIP en el mismo cierre transaccional:

- WIP: parámetro vigente `CTA_WIP`, por defecto `185.0010`.
- Mano de obra: parámetro `CTA_MANO_OBRA_PRODUCCION` con una subcuenta imputable activa, deudora y de clase `GASTOS`.
- Gastos indirectos: parámetro `CTA_GIF_PRODUCCION` con una subcuenta imputable activa, deudora y de clase `GASTOS`.

En el catálogo MFP, `611` y `612` son cuentas agrupadoras. No se deben configurar como cuentas de movimiento; utiliza las subcuentas imputables definidas para cada entidad. Si falta una de las cuentas necesarias, el cierre se rechaza y revierte sus cambios para evitar una contabilización parcial.

Las pruebas unitarias no verifican que estos parámetros existan en una entidad real ni que sus importes/tasas representen la política contable aprobada. Antes de liberar, valida la configuración con el responsable contable y ejecuta una orden de prueba en una base SQL Server dedicada.

## Verificación manual previa a liberar

1. Crear y aprobar una ficha de costo; comprobar que solo haya una versión vigente por producto.
2. Crear una BOM con varios insumos, crear una versión nueva y confirmar que órdenes antiguas conserven su BOM original.
3. Crear una orden, iniciarla y comprobar decremento de existencias y asiento de consumo a WIP.
4. Intentar finalizar con cantidades de consumo omitidas, repetidas o ajenas a la BOM; todas deben rechazarse sin cambios en inventario.
5. Finalizar una orden válida y comprobar ajustes de consumo, costo de producto terminado, asiento de conversión, asiento de terminación y análisis de desviaciones.
6. Registrar una merma y comprobar existencias, valor contable y asiento; repetir con stock insuficiente y confirmar que no se guarde nada.
7. Crear, aprobar y ejecutar un plan; verificar que la producción terminada actualice la cantidad ejecutada.
8. Programar y ejecutar mantenimiento; comprobar el estado, fecha de ejecución y fecha de última revisión del equipo.

## Alcance no cubierto por tests automatizados

- El costo de mantenimiento ya genera asiento al ejecutarse contra `CTA_MANTENIMIENTO`; queda pendiente validar su cuadre en datos reales por entidad.
- La contabilización end-to-end de las órdenes de producción y el aislamiento entre entidades requieren SQL Server.
- Las subcuentas de mano de obra/GIF deben configurarse por entidad y validarse contra la política contable aprobada.
- Las cifras de cobertura son línea base; la ejecución SQL dedicada debe ampliar los tests de flujo de Producción antes de certificar 100%.
