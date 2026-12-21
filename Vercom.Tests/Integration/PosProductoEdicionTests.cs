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
/// Edición remota de productos: reenviar el alta con el mismo uuidLocal y datos nuevos
/// actualiza el producto en vez de duplicarlo; un código de otro producto sigue en 409.
/// </summary>
public class PosProductoEdicionTests
{
    private static PosInventarioService CrearServicio(AppDbContext db)
    {
        var provider = new TestEntidadProvider(TestDb.EntidadIdSeed, TestDb.UsuarioIdSeed, isMaster: true);
        return new PosInventarioService(db, null!, provider, NullLogger<PosInventarioService>.Instance);
    }

    private static CrearProductoPosRequest Alta(Guid uuid, string codigo, string nombre, decimal precio) => new()
    {
        UuidLocal = uuid,
        Codigo = codigo,
        Nombre = nombre,
        UnidadMedida = "U",
        Precio = precio,
        Activo = true
    };

    [DbFact(RequiereDatosBase = true)]
    public async Task ReenviarConDatosNuevosActualizaElProductoSinDuplicarlo()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var servicio = CrearServicio(db);
        var uuid = Guid.NewGuid();
        var codigo = $"TPE-{uuid:N}"[..14].ToUpperInvariant();
        var codigoNuevo = $"TPN-{uuid:N}"[..14].ToUpperInvariant();

        var alta = await servicio.CrearProductoAsync(sesion.EntidadId, Alta(uuid, codigo, "Nombre original", 100m), CancellationToken.None);
        Assert.Null(alta.Error);
        Assert.False(alta.Duplicado);

        var edicion = await servicio.CrearProductoAsync(sesion.EntidadId, Alta(uuid, codigoNuevo, "Nombre editado", 150m), CancellationToken.None);
        Assert.Null(edicion.Error);
        Assert.True(edicion.Duplicado);
        Assert.True(edicion.Result!.Actualizado);
        Assert.Equal(uuid, edicion.Result.Id);

        Assert.Equal(1, await db.Productos.IgnoreQueryFilters().AsNoTracking().CountAsync(p => p.Id == uuid));
        var actualizado = await db.Productos.IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == uuid);
        Assert.Equal(codigoNuevo, actualizado.Codigo);
        Assert.Equal("Nombre editado", actualizado.Nombre);
        Assert.Equal(150m, actualizado.PrecioVentaActual);

        await tx.RollbackAsync();
    }

    [DbFact(RequiereDatosBase = true)]
    public async Task EditarAlCodigoDeOtroProductoEsConflictoYSinCambios()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var sesion = await PosFixture.CrearSesionAsync(db, montoApertura: 500m);
        var servicio = CrearServicio(db);
        var uuidA = Guid.NewGuid();
        var uuidB = Guid.NewGuid();
        var codigoA = $"TPA-{uuidA:N}"[..14].ToUpperInvariant();
        var codigoB = $"TPB-{uuidB:N}"[..14].ToUpperInvariant();

        Assert.Null((await servicio.CrearProductoAsync(sesion.EntidadId, Alta(uuidA, codigoA, "Producto A", 100m), CancellationToken.None)).Error);
        Assert.Null((await servicio.CrearProductoAsync(sesion.EntidadId, Alta(uuidB, codigoB, "Producto B", 200m), CancellationToken.None)).Error);

        var conflicto = await servicio.CrearProductoAsync(sesion.EntidadId, Alta(uuidB, codigoA, "Producto B renombrado", 250m), CancellationToken.None);
        Assert.True(conflicto.Conflict);
        Assert.Contains("Ya existe un producto con el código", conflicto.Error);

        var b = await db.Productos.IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == uuidB);
        Assert.Equal(codigoB, b.Codigo);
        Assert.Equal(200m, b.PrecioVentaActual);

        await tx.RollbackAsync();
    }
}
