using Microsoft.EntityFrameworkCore;
using VERCOM.DTOs;
using VERCOM.Models;
using VERCOM.Security;
using VERCOM.Services;
using Vercom.Tests.Infrastructure;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// P1.1: el heartbeat acepta la foto de la cola local del terminal y el panel la combina
/// con lo que el servidor tiene en `pos_venta_pendiente`, para ver desde el back office
/// qué terminal tiene cola, desde cuándo y con qué error.
/// </summary>
public class PosSaludSyncTests
{
    private static PosService ServicioDe(AppDbContext db, IEntidadProvider provider) =>
        new(db, provider, new ConsecutivoService(db), null!, new NotificacionNula(), null!, null!);

    private static PosVentaPendiente Pendiente(Guid dispositivoId, Guid sesionId, string estado, DateTimeOffset recibido, string? error = null) => new()
    {
        Id = Guid.NewGuid(),
        DispositivoPosId = dispositivoId,
        SesionCajaPosId = sesionId,
        IdempotencyKey = $"salud-{Guid.NewGuid():N}",
        PayloadJson = "{}",
        FechaVentaLocal = recibido,
        FechaRecibidoServidor = recibido,
        Estado = estado,
        MensajeError = error,
        IntentosProcesamiento = estado == "ERROR" ? (short)1 : (short)0
    };

    [DbFact(RequiereDatosBase = true)]
    public async Task ElHeartbeatGuardaLaTelemetriaYLaSaludCombinaServidorYTerminal()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ahora = DateTimeOffset.UtcNow;

        db.PosVentaPendientes.Add(Pendiente(sesion.DispositivoPosId, sesion.SesionId, "PENDIENTE", ahora.AddMinutes(-90)));
        db.PosVentaPendientes.Add(Pendiente(sesion.DispositivoPosId, sesion.SesionId, "ERROR", ahora.AddMinutes(-30),
            "Existencia insuficiente: disponible 0, faltan 1."));
        await db.SaveChangesAsync();

        var provider = new TestEntidadProvider(sesion.EntidadId, TestDb.UsuarioIdSeed, isMaster: true);
        var servicio = ServicioDe(db, provider);

        // Heartbeat sin cuerpo de telemetría: válido y no deja fila TELEMETRIA.
        var sinReporte = await servicio.HeartbeatAsync(sesion.DispositivoPosId);
        Assert.True(sinReporte.Succeeded);
        Assert.Equal(0, await db.PosSyncLogs.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(l => l.DispositivoPosId == sesion.DispositivoPosId && l.TipoSync == "TELEMETRIA"));

        var (ok, mensaje) = await servicio.HeartbeatAsync(sesion.DispositivoPosId, new HeartbeatPosRequest
        {
            VentasPendientes = 3,
            VentasConError = 1,
            AntiguedadPendienteMasAntiguaMin = 45,
            UltimoError = "Existencia insuficiente en el terminal.",
            InventarioPendientes = 2,
            InventarioConError = 0
        });
        Assert.True(ok, mensaje);

        var telemetria = await db.PosSyncLogs.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(l => l.DispositivoPosId == sesion.DispositivoPosId && l.TipoSync == "TELEMETRIA");
        Assert.Equal("POS_SERVIDOR", telemetria.Direccion);
        Assert.Equal("COMPLETADO", telemetria.Estado);
        Assert.Contains("\"ventasPendientes\":3", telemetria.DetalleError);

        var salud = await servicio.GetSaludSyncAsync();
        var delDispositivo = Assert.Single(salud, s => s.DispositivoPosId == sesion.DispositivoPosId);

        // Servidor: 1 pendiente (el más antiguo, ~90 min) y 1 en error con su motivo.
        Assert.Equal(1, delDispositivo.ServidorPendientes);
        Assert.Equal(1, delDispositivo.ServidorConError);
        Assert.NotNull(delDispositivo.ServidorAntiguedadMin);
        Assert.InRange(delDispositivo.ServidorAntiguedadMin!.Value, 89, 95);
        Assert.Contains("Existencia insuficiente", delDispositivo.ServidorUltimoError);

        // Terminal: lo reportado en el heartbeat.
        Assert.NotNull(delDispositivo.TelemetriaEn);
        Assert.Equal(3, delDispositivo.TerminalVentasPendientes);
        Assert.Equal(1, delDispositivo.TerminalVentasConError);
        Assert.Equal(2, delDispositivo.TerminalInventarioPendientes);
        Assert.Equal(0, delDispositivo.TerminalInventarioConError);
        Assert.Equal(45, delDispositivo.TerminalAntiguedadMin);
        Assert.Contains("Existencia insuficiente en el terminal", delDispositivo.TerminalUltimoError);

        await tx.RollbackAsync();
    }
}
