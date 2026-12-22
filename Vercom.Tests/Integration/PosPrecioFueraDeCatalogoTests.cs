using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VERCOM.Models;
using VERCOM.Security;
using VERCOM.Services;
using Vercom.Tests.Infrastructure;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// P1.3: la venta se factura al precio cobrado aunque difiera del catálogo; la desviación
/// queda registrada como notificación `precio_fuera_de_catalogo` (nunca es rechazo).
/// </summary>
public class PosPrecioFueraDeCatalogoTests
{
    private sealed class NotificacionesCapturadas : INotificationService
    {
        public List<(string Titulo, string Mensaje, string Tipo)> Avisos { get; } = new();

        public Task NotifyEntityAsync(Guid entidadId, string title, string message, string type = "info")
        {
            Avisos.Add((title, message, type));
            return Task.CompletedTask;
        }

        public Task NotifyUserAsync(Guid userId, string title, string message, string type = "info") => Task.CompletedTask;
        public Task NotifyMasterAsync(string title, string message, string type = "warning") => Task.CompletedTask;
        public Task EnqueueEventAsync(string eventName, object payload, Guid? entidadId = null) => Task.CompletedTask;
        public Task<int> ProcessPendingWebhooksAsync(int batchSize = 10) => Task.FromResult(0);
    }

    private static PosSincronizacionService CrearServicio(AppDbContext db, INotificationService notificaciones)
    {
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var inventario = new InventoryService(db, contabilidad, parametros, provider, NullLogger<InventoryService>.Instance);
        return new PosSincronizacionService(db, notificaciones, inventario, contabilidad, parametros,
            NullLogger<PosSincronizacionService>.Instance, provider, new ConsecutivoService(db));
    }

    private static async Task<(PosFixture.SesionPos Sesion, PosVentaFixture.ContextoVenta Ctx)> PrepararAsync(AppDbContext db)
    {
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion, existenciaInicial: 50m);

        // Precio de catálogo conocido para comparar.
        var producto = await db.Productos.FirstAsync(p => p.Id == ctx.ProductoId);
        producto.PrecioVentaActual = 100m;
        await db.SaveChangesAsync();
        return (sesion, ctx);
    }

    private static async Task<(string? Error, string Estado)> ProcesarVentaAsync(
        AppDbContext db, PosSincronizacionService sync, PosFixture.SesionPos sesion,
        PosVentaFixture.ContextoVenta ctx, decimal precioUnitario)
    {
        var request = PosVentaFixture.Request(sesion, ctx, cantidad: 2m, precioUnitario: precioUnitario);
        var recibo = await sync.RecibirAsync(request, CancellationToken.None);
        if (recibo.Error is not null) return (recibo.Error, string.Empty);
        var proceso = await sync.ProcesarAsync(sesion.DispositivoPosId, request.IdempotencyKey, CancellationToken.None);
        return (proceso.Error, proceso.Result?.Estado ?? string.Empty);
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task ElPrecioDistintoAlCatalogoFacturaIgualYDejaElRastro()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var (sesion, ctx) = await PrepararAsync(db);
        var notificaciones = new NotificacionesCapturadas();
        var sync = CrearServicio(db, notificaciones);

        var (error, estado) = await ProcesarVentaAsync(db, sync, sesion, ctx, precioUnitario: 150m);

        Assert.Null(error);
        Assert.Equal("PROCESADO", estado);

        var aviso = Assert.Single(notificaciones.Avisos, a => a.Titulo == "precio_fuera_de_catalogo");
        Assert.Equal("warning", aviso.Tipo);
        Assert.Contains("cobrado 150.00", aviso.Mensaje);
        Assert.Contains("catálogo 100.00", aviso.Mensaje);

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task ElPrecioIgualAlCatalogoNoGeneraAviso()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var (sesion, ctx) = await PrepararAsync(db);
        var notificaciones = new NotificacionesCapturadas();
        var sync = CrearServicio(db, notificaciones);

        var (error, estado) = await ProcesarVentaAsync(db, sync, sesion, ctx, precioUnitario: 100m);

        Assert.Null(error);
        Assert.Equal("PROCESADO", estado);
        Assert.DoesNotContain(notificaciones.Avisos, a => a.Titulo == "precio_fuera_de_catalogo");

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task LaToleranciaConfiguradaSuprimeElAviso()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var (sesion, ctx) = await PrepararAsync(db);

        // Desviación del 50% dentro de una tolerancia del 60%: sin aviso.
        var hoy = DateOnly.FromDateTime(DateTime.Today);
        db.ParametroSistemas.Add(new ParametroSistema
        {
            EntidadId = sesion.EntidadId,
            Codigo = "POS_TOLERANCIA_PRECIO_PCT",
            Valor = "60",
            TipoDato = "NUMERIC",
            Descripcion = "Tolerancia de precio de catálogo para auditoría POS (prueba P1.3)",
            VigenteDesde = hoy
        });
        await db.SaveChangesAsync();

        var notificaciones = new NotificacionesCapturadas();
        var sync = CrearServicio(db, notificaciones);
        var (error, estado) = await ProcesarVentaAsync(db, sync, sesion, ctx, precioUnitario: 150m);

        Assert.Null(error);
        Assert.Equal("PROCESADO", estado);
        Assert.DoesNotContain(notificaciones.Avisos, a => a.Titulo == "precio_fuera_de_catalogo");

        await tx.RollbackAsync();
    }
}
