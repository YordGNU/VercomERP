using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VERCOM.Models;
using VERCOM.Security;
using VERCOM.Services;
using Vercom.Tests.Infrastructure;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// Propagación de existencias entre terminales: cuando una caja procesa una venta, las
/// demás deben recibirla en el catálogo incremental. El stock vive en
/// inventario.existencia, así que el filtro por updatedSince debe mirar también esa
/// tabla; si solo mira producto.actualizado_en, el resto de las cajas nunca se entera
/// del descuento y termina vendiendo con existencia vieja.
/// </summary>
public class PosCatalogoExistenciasTests
{
    [DbFact(RequiereDatosBase = true)]
    public async Task LaVentaDeOtraCajaApareceEnElCatalogoIncremental()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion, existenciaInicial: 50m);

        // El producto y su existencia quedaron quietos hace dos horas: sin la venta, el
        // pull incremental de un terminal no debe traerlos.
        var hace = DateTimeOffset.UtcNow.AddHours(-2);
        var producto = await db.Productos.FirstAsync(p => p.Id == ctx.ProductoId);
        producto.ActualizadoEn = hace;
        var existencia = await db.Existencia
            .FirstAsync(e => e.AlmacenId == ctx.AlmacenId && e.ProductoId == ctx.ProductoId);
        existencia.ActualizadoEn = hace;
        await db.SaveChangesAsync();

        var catalogo = new PosCatalogoService(db, null!);
        var desde = DateTimeOffset.UtcNow;
        var antes = await catalogo.GetProductosAsync(ctx.AlmacenId, ctx.EntidadId, null, null, desde, CancellationToken.None);
        Assert.DoesNotContain(antes, p => p.Id == ctx.ProductoId);

        // Venta en este terminal (equivale a la caja X): descuenta existencia.
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var inventario = new InventoryService(db, contabilidad, parametros, provider, NullLogger<InventoryService>.Instance);
        var sync = new PosSincronizacionService(db, new NotificacionNula(), inventario, contabilidad, parametros,
            NullLogger<PosSincronizacionService>.Instance, provider, new ConsecutivoService(db));

        var request = PosVentaFixture.Request(sesion, ctx, cantidad: 3m, precioUnitario: 100m);
        var recibo = await sync.RecibirAsync(request, CancellationToken.None);
        Assert.Null(recibo.Error);
        var proceso = await sync.ProcesarAsync(sesion.DispositivoPosId, request.IdempotencyKey, CancellationToken.None);
        Assert.Null(proceso.Error);

        // La otra caja (que sondea con el updatedSince de antes de la venta) debe recibir el
        // producto con la existencia ya descontada.
        var despues = await catalogo.GetProductosAsync(ctx.AlmacenId, ctx.EntidadId, null, null, desde, CancellationToken.None);
        var vendido = Assert.Single(despues, p => p.Id == ctx.ProductoId);
        Assert.Equal(47m, vendido.Stock);

        // El producto en sí no cambió: el aviso viaja por la existencia, no por la fila del producto.
        var productoDb = await db.Productos.AsNoTracking().FirstAsync(p => p.Id == ctx.ProductoId);
        Assert.True(productoDb.ActualizadoEn <= desde);

        await tx.RollbackAsync();
    }
}
