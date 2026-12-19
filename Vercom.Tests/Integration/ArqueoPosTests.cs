using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Vercom.Tests.Infrastructure;
using VERCOM.DTOs;
using VERCOM.Models;
using VERCOM.Security;
using VERCOM.Services;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// Arqueo y cierre de la sesión de caja del POS.
/// Nota sobre <c>diferencia_arqueo</c>: es una columna calculada en BD
/// (<c>monto_cierre_declarado - monto_cierre_sistema</c>), por eso el código no
/// la asigna y sólo se puede comprobar después de recargar la entidad.
/// P1.4: el sistema se recalcula desde los pagos de las facturas (no desde los
/// contadores acumulados) y el reintento con el mismo declarado es idempotente.
/// </summary>
public class ArqueoPosTests
{
    private static PosCajaService CrearServicio(AppDbContext db)
        => new(db, null!, new ArqueoCajaContableService(db, null!, new ParametroSistemaService(db)));

    [DbFact]
    public async Task CerrarConMontoNegativoSeRechazaSinTocarLaSesion()
    {
        await using var db = TestDb.Create();
        var servicio = CrearServicio(db);

        var (sesion, error, conflict) = await servicio.CerrarAsync(
            Guid.NewGuid(),
            new CerrarSesionCajaPosRequest { MontoCierreDeclarado = -1m },
            CancellationToken.None);

        Assert.Null(sesion);
        Assert.NotNull(error);
        Assert.False(conflict);
    }

    [DbFact]
    public async Task CerrarUnaSesionInexistenteDevuelveVacioSinError()
    {
        await using var db = TestDb.Create();
        var servicio = CrearServicio(db);

        var (sesion, error, conflict) = await servicio.CerrarAsync(
            Guid.NewGuid(),
            new CerrarSesionCajaPosRequest { MontoCierreDeclarado = 0m },
            CancellationToken.None);

        Assert.Null(sesion);
        Assert.Null(error);
        Assert.False(conflict);
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task NoSePuedeCerrarLaCajaConVentasPendientes()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var fixture = await PosFixture.CrearSesionAsync(db, montoApertura: 500m, totalEfectivo: 120m);
        await PosFixture.AgregarVentaPendienteAsync(db, fixture);
        var servicio = CrearServicio(db);

        var (sesion, error, conflict) = await servicio.CerrarAsync(
            fixture.SesionId,
            new CerrarSesionCajaPosRequest { MontoCierreDeclarado = 620m },
            CancellationToken.None);

        Assert.Null(sesion);
        Assert.True(conflict);
        Assert.Contains("pendientes", error, StringComparison.OrdinalIgnoreCase);

        var estado = await db.SesionCajaPos.AsNoTracking()
            .Where(s => s.Id == fixture.SesionId)
            .Select(s => s.Estado)
            .FirstAsync();
        Assert.Equal("ABIERTA", estado);

        await tx.RollbackAsync();
    }

    // P1.4: el sistema se recalcula desde los pagos de las facturas de la sesión; los
    // contadores acumulados pueden desviarse y el cierre los corrige.
    [DbFact(RequiereDatosBase = true)]
    public async Task ElCierreRecalculaElSistemaDesdeLasFacturasYCorrigeLosContadores()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var fixture = await PosFixture.CrearSesionAsync(db, montoApertura: 100m);
        var ctx = await PosVentaFixture.PrepararAsync(db, fixture, existenciaInicial: 50m);
        await ProcesarVentaAsync(db, fixture, ctx, cantidad: 2m, precioUnitario: 125m);

        // Deriva deliberada de los contadores: si el cierre mandara el acumulado,
        // el sistema daría 100 + 999.
        var sesionDb = await db.SesionCajaPos.FirstAsync(s => s.Id == fixture.SesionId);
        sesionDb.TotalEfectivo = 999m;
        sesionDb.TotalVentas = 999m;
        sesionDb.CantidadFacturas = 7;
        await db.SaveChangesAsync();

        var servicio = CrearServicio(db);
        var (sesion, error, conflict) = await servicio.CerrarAsync(
            fixture.SesionId,
            new CerrarSesionCajaPosRequest { MontoCierreDeclarado = 350m },
            CancellationToken.None);

        Assert.Null(error);
        Assert.False(conflict);
        Assert.NotNull(sesion);
        Assert.Equal("CERRADA", sesion!.Estado);
        Assert.Equal(350m, sesion.MontoCierreSistema);
        Assert.Equal(250m, sesion.TotalEfectivo);
        Assert.Equal(250m, sesion.TotalVentas);
        Assert.Equal(1, sesion.CantidadFacturas);
        Assert.NotNull(sesion.FechaCierre);

        var entidad = await db.SesionCajaPos.FirstAsync(s => s.Id == fixture.SesionId);
        await db.Entry(entidad).ReloadAsync();

        Assert.Equal("CERRADA", entidad.Estado);
        Assert.Equal(350m, entidad.MontoCierreSistema);
        // Columna calculada: 350 declarado - 350 del sistema = 0 de descuadre.
        Assert.Equal(0m, entidad.DiferenciaArqueo);
        // Sin descuadre no debe generarse asiento de arqueo.
        Assert.Null(entidad.AsientoCierreId);

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task ElReintentoDelCierreEsIdempotenteYNoDuplicaElAsientoDeArqueo()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var fixture = await PosFixture.CrearSesionAsync(db, montoApertura: 100m);
        var ctx = await PosVentaFixture.PrepararAsync(db, fixture, existenciaInicial: 50m);
        await ProcesarVentaAsync(db, fixture, ctx, cantidad: 2m, precioUnitario: 125m);

        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        await ApuntarSobranteACuentaExistenteAsync(db, fixture.EntidadId);
        var servicio = new PosCajaService(db, new NotificacionNula(),
            new ArqueoCajaContableService(db, contabilidad, parametros));

        // Sobrante de 50: genera asiento de arqueo una sola vez.
        var primero = await servicio.CerrarAsync(
            fixture.SesionId,
            new CerrarSesionCajaPosRequest { MontoCierreDeclarado = 400m },
            CancellationToken.None);
        Assert.Null(primero.Error);
        Assert.False(primero.Conflict);
        Assert.Equal("CERRADA", primero.Sesion!.Estado);
        Assert.Equal(350m, primero.Sesion.MontoCierreSistema);

        var entidad = await db.SesionCajaPos.FirstAsync(s => s.Id == fixture.SesionId);
        await db.Entry(entidad).ReloadAsync();
        Assert.NotNull(entidad.AsientoCierreId);
        Assert.Equal(50m, entidad.DiferenciaArqueo);
        var asientoOriginal = entidad.AsientoCierreId;

        int AsientosDeArqueo() => db.AsientoContables.IgnoreQueryFilters().AsNoTracking()
            .Count(a => a.DocumentoOrigenId == fixture.SesionId
                        && a.DocumentoOrigenTipo == ArqueoCajaContableService.DocumentoOrigenArqueo);
        Assert.Equal(1, AsientosDeArqueo());

        // Reintento con el mismo declarado (p. ej. la respuesta se perdió): 200 idempotente.
        var repetido = await servicio.CerrarAsync(
            fixture.SesionId,
            new CerrarSesionCajaPosRequest { MontoCierreDeclarado = 400m },
            CancellationToken.None);
        Assert.Null(repetido.Error);
        Assert.False(repetido.Conflict);
        Assert.Equal(1, AsientosDeArqueo());

        // Con otro monto sigue siendo conflicto y lo ya guardado no cambia.
        var distinto = await servicio.CerrarAsync(
            fixture.SesionId,
            new CerrarSesionCajaPosRequest { MontoCierreDeclarado = 999m },
            CancellationToken.None);
        Assert.True(distinto.Conflict);

        await db.Entry(entidad).ReloadAsync();
        Assert.Equal(400m, entidad.MontoCierreDeclarado);
        Assert.Equal(asientoOriginal, entidad.AsientoCierreId);

        await tx.RollbackAsync();
    }

    private static async Task ProcesarVentaAsync(AppDbContext db, PosFixture.SesionPos sesion,
        PosVentaFixture.ContextoVenta ctx, decimal cantidad, decimal precioUnitario)
    {
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        var parametros = new ParametroSistemaService(db);
        var contabilidad = new AccountingService(db, null!, provider, new ConsecutivoService(db));
        var inventario = new InventoryService(db, contabilidad, parametros, provider, NullLogger<InventoryService>.Instance);
        var sync = new PosSincronizacionService(db, new NotificacionNula(), inventario, contabilidad, parametros,
            NullLogger<PosSincronizacionService>.Instance, provider, new ConsecutivoService(db));

        var request = PosVentaFixture.Request(sesion, ctx, cantidad: cantidad, precioUnitario: precioUnitario);
        var recibo = await sync.RecibirAsync(request, CancellationToken.None);
        Assert.Null(recibo.Error);
        var proceso = await sync.ProcesarAsync(sesion.DispositivoPosId, request.IdempotencyKey, CancellationToken.None);
        Assert.Null(proceso.Error);
    }

    // El asiento de sobrante resuelve su cuenta por parámetro (fallback 930.0020); para no
    // depender del plan sembrado se apunta a una cuenta de ingresos existente de la entidad.
    private static async Task ApuntarSobranteACuentaExistenteAsync(AppDbContext db, Guid entidadId)
    {
        var cuenta = await db.CuentaContables.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.EntidadId == entidadId && c.Activo && c.Clase == "INGRESOS")
            .OrderBy(c => c.Codigo)
            .Select(c => new { c.Codigo })
            .FirstOrDefaultAsync();
        if (cuenta is null) return;

        var hoy = DateOnly.FromDateTime(DateTime.Today);
        var parametro = await db.ParametroSistemas.IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => p.EntidadId == entidadId && p.Codigo == "CTA_SOBRANTE_CAJA" && p.VigenteDesde == hoy);
        if (parametro is null)
        {
            db.ParametroSistemas.Add(new ParametroSistema
            {
                EntidadId = entidadId,
                Codigo = "CTA_SOBRANTE_CAJA",
                Valor = cuenta.Codigo,
                TipoDato = "STRING",
                Descripcion = "Cuenta de sobrante de arqueo (prueba P1.4)",
                VigenteDesde = hoy
            });
        }
        else
        {
            parametro.Valor = cuenta.Codigo;
        }
        await db.SaveChangesAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task CerrarUnaSesionYaCerradaEsConflictoYNoUnError()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var fixture = await PosFixture.CrearSesionAsync(db, estado: "CERRADA", montoApertura: 100m);
        var servicio = CrearServicio(db);

        var (sesion, error, conflict) = await servicio.CerrarAsync(
            fixture.SesionId,
            new CerrarSesionCajaPosRequest { MontoCierreDeclarado = 100m },
            CancellationToken.None);

        Assert.Null(error);
        Assert.True(conflict);
        Assert.NotNull(sesion);
        Assert.Equal("CERRADA", sesion!.Estado);

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task AbrirCuandoLaCajaYaTieneSesionAbiertaDevuelveLaMismaSesion()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var fixture = await PosFixture.CrearSesionAsync(db, montoApertura: 300m);
        var servicio = CrearServicio(db);

        var (sesion, error, conflict) = await servicio.AbrirAsync(
            new AbrirSesionCajaPosRequest
            {
                DispositivoPosId = fixture.DispositivoPosId,
                CajeroId = fixture.CajeroId,
                MontoApertura = 999m
            },
            CancellationToken.None);

        Assert.Null(error);
        Assert.True(conflict);
        Assert.NotNull(sesion);
        // La sesión es de la caja, no del dispositivo: se reutiliza la existente.
        Assert.Equal(fixture.SesionId, sesion!.Id);
        Assert.Equal(300m, sesion.MontoApertura);

        var cantidad = await db.SesionCajaPos.CountAsync(s => s.CajaId == fixture.CajaId && s.Estado == "ABIERTA");
        Assert.Equal(1, cantidad);

        await tx.RollbackAsync();
    }
}
