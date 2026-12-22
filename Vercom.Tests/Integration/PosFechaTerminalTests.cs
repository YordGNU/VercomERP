using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VERCOM.DTOs;
using VERCOM.Models;
using VERCOM.Security;
using VERCOM.Services;
using Vercom.Tests.Infrastructure;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// P2-S4: el servidor no acepta fechas futuras imposibles del terminal (reloj desviado):
/// si la fecha enviada supera en más de 2 h a la recepción, la factura/movimiento nace con
/// la hora del servidor. Hacia atrás no se clampea (una venta offline legítima llega vieja).
/// </summary>
public class PosFechaTerminalTests
{
    private static PosSincronizacionService CrearSync(AppDbContext db, IEntidadProvider provider)
    {
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var inventario = new InventoryService(db, contabilidad, parametros, provider, NullLogger<InventoryService>.Instance);
        return new PosSincronizacionService(db, new NotificacionNula(), inventario, contabilidad, parametros,
            NullLogger<PosSincronizacionService>.Instance, provider, new ConsecutivoService(db));
    }

    private static RecibirVentaPosRequest ConFecha(RecibirVentaPosRequest original, DateTimeOffset fecha)
    {
        var payload = JsonSerializer.Deserialize<VentaPosPayload>(original.Venta.GetRawText(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var nuevo = new VentaPosPayload
        {
            EntidadId = payload.EntidadId,
            SucursalId = payload.SucursalId,
            ClienteId = payload.ClienteId,
            AlmacenId = payload.AlmacenId,
            TipoMovimientoId = payload.TipoMovimientoId,
            NumeroFactura = payload.NumeroFactura,
            Serie = payload.Serie,
            Fecha = fecha,
            Moneda = payload.Moneda,
            Lineas = payload.Lineas,
            Pagos = payload.Pagos
        };
        return new RecibirVentaPosRequest
        {
            DispositivoPosId = original.DispositivoPosId,
            SesionCajaPosId = original.SesionCajaPosId,
            IdempotencyKey = original.IdempotencyKey,
            FechaVentaLocal = fecha,
            Venta = JsonSerializer.SerializeToElement(nuevo)
        };
    }

    private static async Task<FacturaVentum> VenderConFechaAsync(AppDbContext db, DateTimeOffset fecha)
    {
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion, existenciaInicial: 50m);
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var sync = CrearSync(db, provider);

        var request = ConFecha(PosVentaFixture.Request(sesion, ctx, cantidad: 1m, precioUnitario: 100m), fecha);
        var recibo = await sync.RecibirAsync(request, CancellationToken.None);
        Assert.Null(recibo.Error);
        var proceso = await sync.ProcesarAsync(sesion.DispositivoPosId, request.IdempotencyKey, CancellationToken.None);
        Assert.Null(proceso.Error);
        Assert.Equal("PROCESADO", proceso.Result!.Estado);

        return await db.FacturaVenta.AsNoTracking().FirstAsync(f => f.Id == proceso.Result.FacturaId!.Value);
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task LaFechaFuturaImposibleSeClampeaALaHoraDelServidor()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var enviada = DateTimeOffset.UtcNow.AddHours(5);
        var factura = await VenderConFechaAsync(db, enviada);

        // Nace a la hora de recepción del servidor, no 5 h en el futuro.
        Assert.True(factura.Fecha >= enviada.AddHours(-5).AddMinutes(-1), factura.Fecha.ToString("o"));
        Assert.True(factura.Fecha <= enviada.AddHours(-5).AddMinutes(2), factura.Fecha.ToString("o"));

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task LaFechaPasadaDeUnaVentaOfflineSeRespeta()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var enviada = DateTimeOffset.UtcNow.AddHours(-5);
        var factura = await VenderConFechaAsync(db, enviada);

        Assert.Equal(enviada, factura.Fecha);

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task ElMovimientoConFechaFuturaTambienSeClampea()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion, existenciaInicial: 50m);
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var inventario = new InventoryService(db, contabilidad, parametros, provider, NullLogger<InventoryService>.Instance);
        var servicio = new PosInventarioService(db, inventario, provider, NullLogger<PosInventarioService>.Instance);

        var uuid = Guid.NewGuid();
        var resultado = await servicio.RegistrarMovimientoAsync(sesion.EntidadId, new MovimientoInventarioPosRequest
        {
            UuidLocal = uuid,
            DispositivoPosId = sesion.DispositivoPosId,
            Tipo = "ENTRADA",
            ProductoId = ctx.ProductoId,
            Cantidad = 1m,
            AlmacenId = ctx.AlmacenId,
            CostoUnitario = 60m,
            Fecha = DateTimeOffset.UtcNow.AddHours(5)
        }, CancellationToken.None);
        Assert.Null(resultado.Error);

        var movimiento = await db.MovimientoInventarios.IgnoreQueryFilters().AsNoTracking()
            .FirstAsync(m => m.Id == uuid);
        Assert.InRange(Math.Abs((movimiento.Fecha - movimiento.CreadoEn).TotalMinutes), 0, 2);

        await tx.RollbackAsync();
    }
}
