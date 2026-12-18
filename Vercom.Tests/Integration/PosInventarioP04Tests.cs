using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VERCOM.DTOs;
using VERCOM.Models;
using VERCOM.Services;
using Vercom.Tests.Infrastructure;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// P0.4: productos e inventario desde el terminal. El alta es idempotente por el UUID
/// local (que se usa como Id en el servidor) y los movimientos aplican la existencia
/// del almacén del dispositivo sin duplicarse al reenviar; una merma hecha en una caja
/// debe verse en el catálogo incremental de las demás.
/// </summary>
public class PosInventarioP04Tests
{
    private static PosInventarioService CrearServicio(AppDbContext db)
    {
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var inventario = new InventoryService(db, contabilidad, parametros, provider, NullLogger<InventoryService>.Instance);
        return new PosInventarioService(db, inventario, provider, NullLogger<PosInventarioService>.Instance);
    }

    private static string CodigoPrueba(Guid uuid) => $"T04-{uuid:N}"[..14].ToUpperInvariant();

    [DbFact(RequiereDatosBase = true)]
    public async Task ElProductoCreadoEnElTerminalEsIdempotenteYApareceEnElCatalogo()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var servicio = CrearServicio(db);
        var uuid = Guid.NewGuid();
        var request = new CrearProductoPosRequest
        {
            UuidLocal = uuid,
            DispositivoPosId = sesion.DispositivoPosId,
            Codigo = CodigoPrueba(uuid),
            Nombre = "Producto creado en terminal P04",
            UnidadMedida = "U",
            Precio = 100m
        };

        var primero = await servicio.CrearProductoAsync(sesion.EntidadId, request, CancellationToken.None);
        Assert.Null(primero.Error);
        Assert.False(primero.Duplicado);
        Assert.Equal(uuid, primero.Result!.Id);
        Assert.Equal(uuid, primero.Result.ServerId);

        // Reenviar el mismo alta (sync que no confirmó) no crea otro producto.
        var segundo = await servicio.CrearProductoAsync(sesion.EntidadId, request, CancellationToken.None);
        Assert.Null(segundo.Error);
        Assert.True(segundo.Duplicado);
        Assert.Equal(uuid, segundo.Result!.Id);
        Assert.Equal(1, await db.Productos.IgnoreQueryFilters().AsNoTracking().CountAsync(p => p.Id == uuid));

        // Aparece en el catálogo que descargan los demás terminales.
        var almacenId = await db.DispositivoPos.AsNoTracking()
            .Where(d => d.Id == sesion.DispositivoPosId).Select(d => d.AlmacenId).FirstAsync();
        var catalogo = new PosCatalogoService(db, null!);
        var productos = await catalogo.GetProductosAsync(
            almacenId, sesion.EntidadId, null, null, DateTimeOffset.UtcNow.AddMinutes(-1), CancellationToken.None);
        var publicado = Assert.Single(productos, p => p.Id == uuid);
        Assert.Equal(request.Codigo, publicado.Codigo);
        Assert.Equal(100m, publicado.PrecioVentaActual);

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task ElCodigoDuplicadoConOtroUuidEsConflicto()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var servicio = CrearServicio(db);
        var codigo = CodigoPrueba(Guid.NewGuid());

        var primero = await servicio.CrearProductoAsync(sesion.EntidadId, new CrearProductoPosRequest
        {
            UuidLocal = Guid.NewGuid(),
            DispositivoPosId = sesion.DispositivoPosId,
            Codigo = codigo,
            Nombre = "Producto P04 original",
            UnidadMedida = "UN",
            Precio = 50m
        }, CancellationToken.None);
        Assert.Null(primero.Error);

        var duplicado = await servicio.CrearProductoAsync(sesion.EntidadId, new CrearProductoPosRequest
        {
            UuidLocal = Guid.NewGuid(),
            DispositivoPosId = sesion.DispositivoPosId,
            Codigo = codigo,
            Nombre = "Otro producto con el mismo código",
            UnidadMedida = "UN",
            Precio = 60m
        }, CancellationToken.None);

        Assert.True(duplicado.Conflict);
        Assert.Contains("Ya existe un producto con el código", duplicado.Error);
        Assert.Equal(1, await db.Productos.IgnoreQueryFilters().AsNoTracking().CountAsync(p => p.Codigo == codigo));

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task LaEntradaEsIdempotenteAplicaExistenciaYSeVeEnElCatalogoIncremental()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion, existenciaInicial: 10m);
        var servicio = CrearServicio(db);
        var desde = DateTimeOffset.UtcNow.AddMinutes(-1);

        var uuid = Guid.NewGuid();
        var request = new MovimientoInventarioPosRequest
        {
            UuidLocal = uuid,
            DispositivoPosId = sesion.DispositivoPosId,
            Tipo = "ENTRADA",
            ProductoId = ctx.ProductoId,
            Cantidad = 5m,
            AlmacenId = ctx.AlmacenId,
            CostoUnitario = 60m,
            Nota = "Entrada de prueba P04"
        };

        var primero = await servicio.RegistrarMovimientoAsync(sesion.EntidadId, request, CancellationToken.None);
        Assert.Null(primero.Error);
        Assert.False(primero.Duplicado);
        Assert.Equal(uuid, primero.Result!.Id);

        // El reenvío no suma otra vez.
        var segundo = await servicio.RegistrarMovimientoAsync(sesion.EntidadId, request, CancellationToken.None);
        Assert.Null(segundo.Error);
        Assert.True(segundo.Duplicado);

        var stock = await db.Existencia.AsNoTracking()
            .Where(e => e.AlmacenId == ctx.AlmacenId && e.ProductoId == ctx.ProductoId)
            .Select(e => e.Cantidad).FirstAsync();
        Assert.Equal(15m, stock);

        // El movimiento quedó registrado como del canal POS con la referencia del terminal.
        var movimiento = await db.MovimientoInventarios.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(m => m.Id == uuid);
        Assert.Equal("POS", movimiento.Canal);
        Assert.Equal("POS_INVENTARIO", movimiento.ReferenciaExternaTipo);
        Assert.Equal(uuid, movimiento.ReferenciaExternaId);
        Assert.Equal(sesion.DispositivoPosId, movimiento.DispositivoPosId);

        // Otra caja lo ve en el pull incremental.
        var catalogo = new PosCatalogoService(db, null!);
        var productos = await catalogo.GetProductosAsync(ctx.AlmacenId, ctx.EntidadId, null, null, desde, CancellationToken.None);
        var publicado = Assert.Single(productos, p => p.Id == ctx.ProductoId);
        Assert.Equal(15m, publicado.Stock);

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task LaMermaDescuentaYLaQueSuperaElStockSeRechazaSinAplicar()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion, existenciaInicial: 10m);
        var servicio = CrearServicio(db);

        var merma = await servicio.RegistrarMovimientoAsync(sesion.EntidadId, new MovimientoInventarioPosRequest
        {
            UuidLocal = Guid.NewGuid(),
            DispositivoPosId = sesion.DispositivoPosId,
            Tipo = "MERMA",
            ProductoId = ctx.ProductoId,
            Cantidad = 4m,
            AlmacenId = ctx.AlmacenId,
            Nota = "Ruptura/Daño"
        }, CancellationToken.None);
        Assert.Null(merma.Error);

        var stockTrasMerma = await db.Existencia.AsNoTracking()
            .Where(e => e.AlmacenId == ctx.AlmacenId && e.ProductoId == ctx.ProductoId)
            .Select(e => e.Cantidad).FirstAsync();
        Assert.Equal(6m, stockTrasMerma);

        var uuidExcedida = Guid.NewGuid();
        var excedida = await servicio.RegistrarMovimientoAsync(sesion.EntidadId, new MovimientoInventarioPosRequest
        {
            UuidLocal = uuidExcedida,
            DispositivoPosId = sesion.DispositivoPosId,
            Tipo = "MERMA",
            ProductoId = ctx.ProductoId,
            Cantidad = 99m,
            AlmacenId = ctx.AlmacenId
        }, CancellationToken.None);
        Assert.True(excedida.Conflict);
        Assert.Contains("Stock insuficiente", excedida.Error);

        // Sin movimiento ni descuento fantasma.
        Assert.False(await db.MovimientoInventarios.IgnoreQueryFilters().AsNoTracking().AnyAsync(m => m.Id == uuidExcedida));
        var stockFinal = await db.Existencia.AsNoTracking()
            .Where(e => e.AlmacenId == ctx.AlmacenId && e.ProductoId == ctx.ProductoId)
            .Select(e => e.Cantidad).FirstAsync();
        Assert.Equal(6m, stockFinal);

        await tx.RollbackAsync();
    }
}
