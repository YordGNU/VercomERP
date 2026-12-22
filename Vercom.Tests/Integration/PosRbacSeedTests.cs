using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VERCOM.Models;
using VERCOM.Services;
using Vercom.Tests.Infrastructure;
using Xunit;

namespace Vercom.Tests.Integration;

/// <summary>
/// El snapshot RBAC del POS solo lista usuarios con algun rol POS_*. El usuario
/// maestro (rol MASTER) no aparecia, el terminal no recibia permisos como
/// cerrar_caja y el cierre de turno quedaba bloqueado. PosApiSeed le asigna
/// POS_ADMIN al arrancar si todavia no tiene ningun rol POS.
/// </summary>
public class PosRbacSeedTests
{
    [DbFact(RequiereDatosBase = true)]
    public async Task MasterRecibePosAdminCuandoSoloTieneRolMaster()
    {
        await using var db = TestDb.Create();
        await using var tx = await db.Database.BeginTransactionAsync();

        var master = await db.Usuarios.IgnoreQueryFilters()
            .FirstAsync(u => u.NombreUsuario == "master");
        var rolMaster = await db.Rols.IgnoreQueryFilters()
            .FirstAsync(r => r.Codigo == "MASTER");

        var rolesPrevios = await db.UsuarioRols
            .Where(ur => ur.UsuarioId == master.Id)
            .ToListAsync();
        db.UsuarioRols.RemoveRange(rolesPrevios.Where(ur => ur.RolId != rolMaster.Id));
        await db.SaveChangesAsync();
        // En una BD recien sembrada (CI) el rol POS_ADMIN aun no existe: lo crea
        // PosApiSeed.Initialize, asi que no se puede consultar todavia.
        Assert.False(await db.UsuarioRols
            .AnyAsync(ur => ur.UsuarioId == master.Id && ur.RolId != rolMaster.Id));

        var services = new ServiceCollection();
        services.AddSingleton(db);
        var provider = services.BuildServiceProvider();

        await PosApiSeed.Initialize(provider);

        var rolPosAdmin = await db.Rols.IgnoreQueryFilters()
            .FirstAsync(r => r.Codigo == "POS_ADMIN");
        Assert.True(await db.UsuarioRols
            .AnyAsync(ur => ur.UsuarioId == master.Id && ur.RolId == rolPosAdmin.Id));
        await tx.RollbackAsync();
    }
}
