using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Vercom.Tests.Infrastructure;
using VERCOM.DTOs;
using VERCOM.Models;
using VERCOM.Services;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// Guardas de dispositivo/entidad en la API de sincronizacion (endurecimiento):
/// la clave idempotente no puede reutilizarse con otro contenido, la venta debe
/// corresponder al dispositivo (entidad/sucursal/almacen) y un solicitante de otra
/// entidad no puede ver ni descartar pendientes ajenos.
/// </summary>
public class PosDispositivoGuardTests
{
    private static PosSincronizacionService CrearServicio(AppDbContext db, TestEntidadProvider provider)
    {
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var inventario = new InventoryService(db, contabilidad, parametros, provider, NullLogger<InventoryService>.Instance);
        return new PosSincronizacionService(db, new NotificacionNula(), inventario, contabilidad, parametros,
            NullLogger<PosSincronizacionService>.Instance, provider, new ConsecutivoService(db));
    }

    private static RecibirVentaPosRequest ConVenta(RecibirVentaPosRequest original, JsonElement venta) => new()
    {
        DispositivoPosId = original.DispositivoPosId,
        SesionCajaPosId = original.SesionCajaPosId,
        IdempotencyKey = original.IdempotencyKey,
        FechaVentaLocal = original.FechaVentaLocal,
        Venta = venta
    };

    private static JsonElement VentaVariante(RecibirVentaPosRequest req, Action<JsonObject> tocar, bool indentado = false)
    {
        var obj = JsonNode.Parse(req.Venta.GetRawText())!.AsObject();
        tocar(obj);
        var texto = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = indentado });
        return JsonDocument.Parse(texto).RootElement.Clone();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task DuplicadoConLaMismaVentaDevuelveLaExistenteAunqueCambieElFormatoJson()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var sync = CrearServicio(db, provider);
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion);
        var req = PosVentaFixture.Request(sesion, ctx, cantidad: 1m);

        var primera = await sync.RecibirAsync(req, CancellationToken.None);
        Assert.True(primera.Accepted);

        // Mismo contenido, distinto formato (indentado): es el mismo reintento, no un abuso.
        var repetida = ConVenta(req, VentaVariante(req, _ => { }, indentado: true));
        var segunda = await sync.RecibirAsync(repetida, CancellationToken.None);

        Assert.Null(segunda.Error);
        Assert.False(segunda.Accepted);
        Assert.Equal(req.IdempotencyKey, segunda.Result!.IdempotencyKey);
        Assert.Equal(1, await db.PosVentaPendientes.AsNoTracking()
            .CountAsync(p => p.IdempotencyKey == req.IdempotencyKey));
        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task DuplicadoConOtroContenidoEsConflicto()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var sync = CrearServicio(db, provider);
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion);
        var req = PosVentaFixture.Request(sesion, ctx, cantidad: 1m);
        Assert.True((await sync.RecibirAsync(req, CancellationToken.None)).Accepted);

        var otraVenta = ConVenta(req, VentaVariante(req, o => o["Serie"] = "B"));
        var resultado = await sync.RecibirAsync(otraVenta, CancellationToken.None);

        Assert.True(resultado.Conflict);
        Assert.Contains("ya fue usada con otro contenido", resultado.Error);
        Assert.Equal(1, await db.PosVentaPendientes.AsNoTracking()
            .CountAsync(p => p.IdempotencyKey == req.IdempotencyKey));
        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task VentaDeOtraSucursalNoSeRecibeEnElDispositivo()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var sync = CrearServicio(db, provider);
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion);
        var req = PosVentaFixture.Request(sesion, ctx, cantidad: 1m);

        var ajena = ConVenta(req, VentaVariante(req, o => o["SucursalId"] = Guid.NewGuid().ToString()));
        var resultado = await sync.RecibirAsync(ajena, CancellationToken.None);

        Assert.True(resultado.Conflict);
        Assert.Contains("no corresponde a la entidad, sucursal y almacén", resultado.Error);
        Assert.Equal(0, await db.PosVentaPendientes.AsNoTracking()
            .CountAsync(p => p.IdempotencyKey == req.IdempotencyKey));
        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task OtraEntidadNoVeNiDescartaPendientesDelDispositivo()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var sync = CrearServicio(db, provider);
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var ctx = await PosVentaFixture.PrepararAsync(db, sesion);
        var req = PosVentaFixture.Request(sesion, ctx, cantidad: 1m);
        Assert.True((await sync.RecibirAsync(req, CancellationToken.None)).Accepted);

        var ajeno = CrearServicio(db, new TestEntidadProvider(Guid.NewGuid(), TestDb.UsuarioIdSeed, isMaster: false));

        Assert.Null(await ajeno.EstadoAsync(sesion.DispositivoPosId, req.IdempotencyKey, CancellationToken.None));
        Assert.Empty(await ajeno.PendientesAsync(sesion.DispositivoPosId, CancellationToken.None));
        var descarte = await ajeno.DescartarAsync(sesion.DispositivoPosId, req.IdempotencyKey, CancellationToken.None);
        Assert.False(descarte.Succeeded);

        // La venta sigue pendiente e intacta para su dispositivo.
        var estado = await sync.EstadoAsync(sesion.DispositivoPosId, req.IdempotencyKey, CancellationToken.None);
        Assert.Equal("PENDIENTE", estado!.Estado);
        await tx.RollbackAsync();
    }
}
