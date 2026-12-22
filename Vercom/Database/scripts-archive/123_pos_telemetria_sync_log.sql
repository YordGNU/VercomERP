-- 123_pos_telemetria_sync_log.sql
-- P1.1: el heartbeat del POS reporta la foto de su cola local (ventas/inventario
-- pendientes y con error, antigüedad y último error). Se persiste una fila
-- TELEMETRIA por heartbeat en integracion.pos_sync_log; el CHECK de tipo_sync
-- no admitia ese valor. Idempotente: elimina los CHECK de tipo_sync que aun no
-- lo incluyen y agrega el nuevo solo si falta.
SET NOCOUNT ON;

-- direccion es nvarchar(10) pero su CHECK admite POS_SERVIDOR/SERVIDOR_POS (12 chars):
-- se ensancha a 15 para que los valores del propio CHECK quepan en la columna.
IF COL_LENGTH('integracion.pos_sync_log', 'direccion') < 30
    ALTER TABLE [integracion].[pos_sync_log] ALTER COLUMN [direccion] NVARCHAR(15) NOT NULL;

DECLARE @name SYSNAME;
WHILE EXISTS (
    SELECT 1
    FROM sys.check_constraints cc
    JOIN sys.tables t ON t.object_id = cc.parent_object_id
    JOIN sys.schemas s ON s.schema_id = t.schema_id
    WHERE s.name = 'integracion' AND t.name = 'pos_sync_log'
      AND cc.definition LIKE '%tipo_sync%' AND cc.definition NOT LIKE '%TELEMETRIA%'
)
BEGIN
    SELECT TOP 1 @name = cc.name
    FROM sys.check_constraints cc
    JOIN sys.tables t ON t.object_id = cc.parent_object_id
    JOIN sys.schemas s ON s.schema_id = t.schema_id
    WHERE s.name = 'integracion' AND t.name = 'pos_sync_log'
      AND cc.definition LIKE '%tipo_sync%' AND cc.definition NOT LIKE '%TELEMETRIA%';
    EXEC ('ALTER TABLE [integracion].[pos_sync_log] DROP CONSTRAINT [' + @name + ']');
END

IF NOT EXISTS (
    SELECT 1
    FROM sys.check_constraints cc
    JOIN sys.tables t ON t.object_id = cc.parent_object_id
    JOIN sys.schemas s ON s.schema_id = t.schema_id
    WHERE s.name = 'integracion' AND t.name = 'pos_sync_log'
      AND cc.definition LIKE '%TELEMETRIA%'
)
BEGIN
    ALTER TABLE [integracion].[pos_sync_log] WITH CHECK ADD CHECK
        (([tipo_sync]='COMPLETA' OR [tipo_sync]='VENTAS_SUBIDA' OR [tipo_sync]='EXISTENCIAS'
          OR [tipo_sync]='PRECIOS' OR [tipo_sync]='CATALOGO' OR [tipo_sync]='TELEMETRIA'));
END
