using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VERCOM.Models;
using VERCOM.Security;
using VERCOM.Services;
using Vercom.Tests.Infrastructure;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// El cierre web (`PosService.CloseSessionAsync`) concilia igual que el API POS (P1.4):
/// recalcula desde los pagos de las facturas y es idempotente ante el mismo declarado.
/// </summary>
public class PosCierreWebTests
{
    private static PosService CrearServicio(AppDbContext db, IEntidadProvider provider)
    {
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var arqueo = new ArqueoCajaContableService(db, contabilidad, parametros);
        return new PosService(db, provider, new ConsecutivoService(db), null!, new NotificacionNula(), arqueo, null!);
    }

    private static async Task ProcesarVentaAsync(AppDbContext db, PosFixture.SesionPos sesion,
        PosVentaFixture.ContextoVenta ctx, decimal cantidad, decimal precioUnitario, IEntidadProvider provider)
    {
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var inventario = new InventoryService(db, contabilidad, parametros, provider, NullLogger<InventoryService>.Instance);
        var sync = new PosSincronizacionService(db, new NotificacionNula(), inventario, contabilidad, parametros,
            NullLogger<PosSincronizacionService>.Instance, provider, new ConsecutivoService(db));

        var request = PosVentaFixture.Request(sesion, ctx, cantidad: cantidad, precioUnitario: precioUnitario);
        Assert.Null((await sync.RecibirAsync(request, CancellationToken.None)).Error);
        Assert.Null((await sync.ProcesarAsync(sesion.DispositivoPosId, request.IdempotencyKey, CancellationToken.None)).Error);
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task ElCierreWebRecalculaDesdeLasFacturasYEsIdempotente()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var fixture = await PosFixture.CrearSesionAsync(db, montoApertura: 100m);
        var ctx = await PosVentaFixture.PrepararAsync(db, fixture, existenciaInicial: 50m);
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        await ProcesarVentaAsync(db, fixture, ctx, cantidad: 2m, precioUnitario: 125m, provider);

        // Deriva deliberada: el cierre web debe ignorar el contador y recalcular (100 + 250).
        var sesionDb = await db.SesionCajaPos.FirstAsync(s => s.Id == fixture.SesionId);
        sesionDb.TotalEfectivo = 999m;
        sesionDb.TotalVentas = 999m;
        sesionDb.CantidadFacturas = 7;
        await db.SaveChangesAsync();

        var servicio = CrearServicio(db, provider);
        var (ok, mensaje) = await servicio.CloseSessionAsync(fixture.SesionId, 350m, "nota de prueba", fixture.CajeroId);
        Assert.True(ok, mensaje);

        var entidad = await db.SesionCajaPos.FirstAsync(s => s.Id == fixture.SesionId);
        await db.Entry(entidad).ReloadAsync();
        Assert.Equal("CERRADA", entidad.Estado);
        Assert.Equal(350m, entidad.MontoCierreSistema);
        Assert.Equal(250m, entidad.TotalEfectivo);
        Assert.Equal(250m, entidad.TotalVentas);
        Assert.Equal(1, entidad.CantidadFacturas);
        Assert.Equal("nota de prueba", entidad.ObservacionesCierre);

        // Reintento con el mismo declarado: exito idempotente; con otro: rechazo sin tocar lo guardado.
        var repetido = await servicio.CloseSessionAsync(fixture.SesionId, 350m, "nota de prueba", fixture.CajeroId);
        Assert.True(repetido.Succeeded, repetido.Message);

        var distinto = await servicio.CloseSessionAsync(fixture.SesionId, 999m, "nota de prueba", fixture.CajeroId);
        Assert.False(distinto.Succeeded);

        await db.Entry(entidad).ReloadAsync();
        Assert.Equal(350m, entidad.MontoCierreDeclarado);

        await tx.RollbackAsync();
    }
}
