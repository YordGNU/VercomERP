using Microsoft.EntityFrameworkCore;
using VERCOM.Models;

namespace VERCOM.Services;

public interface IConsecutivoService
{
    Task<string> ObtenerSiguienteNumeroAsync(Guid entidadId, Guid? sucursalId, string tipoDocumento, string serie);
    Task<long> ObtenerSiguienteNumeroLongAsync(Guid entidadId, Guid? sucursalId, string tipoDocumento, string serie);
    Task AsegurarNumeroUsadoAsync(Guid entidadId, Guid? sucursalId, string tipoDocumento, string serie, long numero);
}

public class ConsecutivoService : IConsecutivoService
{
    private readonly AppDbContext _context;

    public ConsecutivoService(AppDbContext context)
    {
        _context = context;
    }

    public async Task<string> ObtenerSiguienteNumeroAsync(Guid entidadId, Guid? sucursalId, string tipoDocumento, string serie)
    {
        var consecutivo = await ObtenerSiguienteCoreAsync(entidadId, sucursalId, tipoDocumento, serie);
        return consecutivo.UltimoNumero.ToString().PadLeft(consecutivo.LongitudPadding, '0');
    }

    public async Task<long> ObtenerSiguienteNumeroLongAsync(Guid entidadId, Guid? sucursalId, string tipoDocumento, string serie)
    {
        var consecutivo = await ObtenerSiguienteCoreAsync(entidadId, sucursalId, tipoDocumento, serie);
        return consecutivo.UltimoNumero;
    }

    private async Task<Consecutivo> ObtenerSiguienteCoreAsync(Guid entidadId, Guid? sucursalId, string tipoDocumento, string serie)
    {
        // RNF-51: Usar UPDLOCK para garantizar exclusión mutua en la transacción.
        // Si el llamador ya abrió una transacción, se reutiliza (el bloqueo dura hasta
        // que finalice la externa); de lo contrario se abre una propia.
        var ownsTransaction = _context.Database.CurrentTransaction == null;
        var transaction = ownsTransaction ? await _context.Database.BeginTransactionAsync() : null;
        try
        {
            var consecutivo = await ObtenerConBloqueoAsync(entidadId, sucursalId, tipoDocumento, serie);

            if (consecutivo == null)
            {
                // Inicializar si no existe
                consecutivo = new Consecutivo
                {
                    EntidadId = entidadId,
                    SucursalId = sucursalId,
                    TipoDocumento = tipoDocumento,
                    Serie = serie,
                    UltimoNumero = 1,
                    LongitudPadding = 8,
                    ActualizadoEn = DateTimeOffset.Now
                };
                _context.Consecutivos.Add(consecutivo);
            }
            else
            {
                consecutivo.UltimoNumero++;
                consecutivo.ActualizadoEn = DateTimeOffset.Now;
            }

            await _context.SaveChangesAsync();
            if (ownsTransaction) await transaction!.CommitAsync();

            return consecutivo;
        }
        finally
        {
            if (transaction != null) await transaction.DisposeAsync();
        }
    }

    // Lock de fila compartido por la numeración normal y por el ajuste desde las ventas
    // POS (AsegurarNumeroUsadoAsync).
    private Task<Consecutivo?> ObtenerConBloqueoAsync(Guid entidadId, Guid? sucursalId, string tipoDocumento, string serie)
    {
        const string sql = @"
            SELECT * FROM nucleo.consecutivo WITH (UPDLOCK, ROWLOCK)
            WHERE entidad_id = {0}
            AND (sucursal_id = {1} OR ({1} IS NULL AND sucursal_id IS NULL))
            AND tipo_documento = {2}
            AND serie = {3}";

        return _context.Consecutivos
            .FromSqlRaw(sql, entidadId, (object?)sucursalId ?? DBNull.Value, tipoDocumento, serie)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Deja el consecutivo al menos en <paramref name="numero"/>. Las ventas POS llegan con la
    /// numeración que asignó el terminal y no pasan por ObtenerSiguienteNumeroAsync, así que sin
    /// este ajuste el ERP podría emitir después una factura con la misma serie y número.
    /// </summary>
    public async Task AsegurarNumeroUsadoAsync(Guid entidadId, Guid? sucursalId, string tipoDocumento, string serie, long numero)
    {
        if (numero <= 0) return;

        var ownsTransaction = _context.Database.CurrentTransaction == null;
        var transaction = ownsTransaction ? await _context.Database.BeginTransactionAsync() : null;
        try
        {
            var consecutivo = await ObtenerConBloqueoAsync(entidadId, sucursalId, tipoDocumento, serie);
            if (consecutivo == null)
            {
                _context.Consecutivos.Add(new Consecutivo
                {
                    EntidadId = entidadId,
                    SucursalId = sucursalId,
                    TipoDocumento = tipoDocumento,
                    Serie = serie,
                    UltimoNumero = numero,
                    LongitudPadding = 8,
                    ActualizadoEn = DateTimeOffset.Now
                });
            }
            else if (consecutivo.UltimoNumero < numero)
            {
                consecutivo.UltimoNumero = numero;
                consecutivo.ActualizadoEn = DateTimeOffset.Now;
            }
            else
            {
                return; // ya está por delante: nada que ajustar
            }

            await _context.SaveChangesAsync();
            if (ownsTransaction) await transaction!.CommitAsync();
        }
        finally
        {
            if (transaction != null) await transaction.DisposeAsync();
        }
    }
}