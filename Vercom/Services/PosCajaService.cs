using Microsoft.EntityFrameworkCore;
using VERCOM.DTOs;
using VERCOM.Models;

namespace VERCOM.Services;

public sealed class PosCajaService
{
    private readonly AppDbContext _db;
    private readonly INotificationService _notifications;
    private readonly ArqueoCajaContableService _arqueo;

    public PosCajaService(AppDbContext db, INotificationService notifications, ArqueoCajaContableService arqueo)
    {
        _db = db;
        _notifications = notifications;
        _arqueo = arqueo;
    }

    public async Task<(SesionCajaPosDto? Sesion, string? Error, bool Conflict)> AbrirAsync(AbrirSesionCajaPosRequest request, CancellationToken cancellationToken)
    {
        if (request.DispositivoPosId == Guid.Empty || request.CajeroId == Guid.Empty || request.MontoApertura < 0)
            return (null, "DispositivoPosId, CajeroId y monto de apertura son obligatorios.", false);

        var device = await _db.DispositivoPos.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.DispositivoPosId && (x.Estado == "ACTIVO" || x.Estado == "ONLINE"), cancellationToken);
        if (device is null) return (null, "Dispositivo POS no encontrado o inactivo.", false);

        // La sesión es compartida por todos los dispositivos de la misma caja: si ya hay
        // una ABIERTA para esa caja, se devuelve (aunque la haya abierto otro dispositivo).
        var open = await _db.SesionCajaPos.FirstOrDefaultAsync(x => x.CajaId == device.CajaId && x.Estado == "ABIERTA", cancellationToken);
        if (open is not null) return (Map(open), null, true);

        var session = new SesionCajaPo
        {
            Id = Guid.NewGuid(),
            CajaId = device.CajaId,
            DispositivoPosId = request.DispositivoPosId,
            CajeroId = request.CajeroId,
            FechaApertura = DateTimeOffset.UtcNow,
            MontoApertura = request.MontoApertura,
            TotalVentas = 0,
            TotalEfectivo = 0,
            TotalTransfermovil = 0,
            TotalEnzona = 0,
            TotalOtrosMedios = 0,
            CantidadFacturas = 0,
            Estado = "ABIERTA"
        };
        _db.SesionCajaPos.Add(session);
        try { await _db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            // Dos peticiones concurrentes pueden violar el índice único de sesión abierta;
            // se resuelve devolviendo la sesión existente en vez de un 500.
            var existing = await _db.SesionCajaPos.AsNoTracking()
                .FirstOrDefaultAsync(x => x.CajaId == device.CajaId && x.Estado == "ABIERTA", cancellationToken);
            if (existing is not null) return (Map(existing), null, true);
            throw;
        }

        await _notifications.NotifyEntityAsync(device.EntidadId, "Sesión de caja abierta",
            $"{device.Nombre} abrió una sesión POS con {request.MontoApertura:N2} de apertura.", "success");

        return (Map(session), null, false);
    }

    public async Task<SesionCajaPosDto?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var session = await _db.SesionCajaPos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        return session is null ? null : Map(session);
    }

    public async Task<SesionCajaPosDto?> GetActualAsync(Guid dispositivoPosId, CancellationToken cancellationToken)
    {
        if (dispositivoPosId == Guid.Empty) return null;
        var device = await _db.DispositivoPos.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == dispositivoPosId, cancellationToken);
        if (device is null) return null;
        var session = await _db.SesionCajaPos.AsNoTracking()
            .FirstOrDefaultAsync(x => x.CajaId == device.CajaId && x.Estado == "ABIERTA", cancellationToken);
        return session is null ? null : Map(session);
    }

    /// <summary>
    /// P1.4: cierre conciliado. El monto del sistema se recalcula desde las facturas
    /// EMITIDAS de la sesión (sus pagos por forma) y los movimientos de caja de la sesión,
    /// no desde los contadores acumulados (que pueden desviarse); los contadores quedan
    /// corregidos con el recálculo. El reintento con el mismo monto declarado es idempotente
    /// (200, sin duplicar el asiento de arqueo); con otro monto responde 409 con la sesión
    /// ya cerrada, como antes.
    /// </summary>
    public async Task<(SesionCajaPosDto? Sesion, string? Error, bool Conflict)> CerrarAsync(Guid id, CerrarSesionCajaPosRequest request, CancellationToken cancellationToken)
    {
        if (request.MontoCierreDeclarado < 0) return (null, "El monto de cierre no puede ser negativo.", false);

        var ownsTransaction = _db.Database.CurrentTransaction == null;
        await using var transaction = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
            : null;
        try
        {
            var session = await _db.SesionCajaPos.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            if (session is null) return (null, null, false);

            if (session.Estado == "CERRADA")
            {
                var mismoDeclarado = session.MontoCierreDeclarado is { } previo
                    && previo == request.MontoCierreDeclarado;
                return (Map(session), null, !mismoDeclarado);
            }
            if (session.Estado != "ABIERTA") return (Map(session), null, true);

            var pendientes = await _db.PosVentaPendientes.AnyAsync(x => x.SesionCajaPosId == session.Id && x.Estado == "PENDIENTE", cancellationToken);
            if (pendientes) return (null, "No se puede cerrar la caja con ventas pendientes de procesar.", true);

            var (totalVentas, totalEfectivo, totalTransfermovil, totalEnzona, totalOtros, cantidadFacturas, ajusteCaja)
                = await RecalcularTotalesAsync(session.Id, cancellationToken);

            session.FechaCierre = DateTimeOffset.UtcNow;
            session.MontoCierreDeclarado = request.MontoCierreDeclarado;
            session.TotalVentas = totalVentas;
            session.TotalEfectivo = totalEfectivo;
            session.TotalTransfermovil = totalTransfermovil;
            session.TotalEnzona = totalEnzona;
            session.TotalOtrosMedios = totalOtros;
            session.CantidadFacturas = cantidadFacturas;
            session.MontoCierreSistema = session.MontoApertura + totalEfectivo + ajusteCaja;
            var diferencia = request.MontoCierreDeclarado - session.MontoCierreSistema.Value;

            if (diferencia != 0)
            {
                var asientoId = await ContabilizarYGuardarCierreAsync(session, diferencia, cancellationToken);
                if (asientoId == Guid.Empty)
                {
                    if (ownsTransaction) await transaction!.RollbackAsync(cancellationToken);
                    return (null, "No se pudo contabilizar el arqueo: revise la configuración de cuentas contables.", false);
                }
            }
            else
            {
                session.Estado = "CERRADA";
                await _db.SaveChangesAsync(cancellationToken);
            }

            if (ownsTransaction) await transaction!.CommitAsync(cancellationToken);
            return (Map(session), null, false);
        }
        catch
        {
            if (ownsTransaction) await transaction!.RollbackAsync(cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Recálculo conciliado desde las fuentes: pagos de las facturas EMITIDAS de la sesión
    /// (mismo criterio que los contadores al procesar: efectivo neto de vuelto) y movimientos
    /// de caja de la sesión (INGRESO/ENTRADA suman, RETIRO/SALIDA restan; la tabla hoy no
    /// tiene escritores, así que el ajuste es 0 hasta que existan).
    /// </summary>
    private async Task<(decimal TotalVentas, decimal TotalEfectivo, decimal TotalTransfermovil, decimal TotalEnzona, decimal TotalOtros, int CantidadFacturas, decimal AjusteCaja)> RecalcularTotalesAsync(Guid sesionId, CancellationToken cancellationToken)
    {
        var facturas = await _db.FacturaVenta.AsNoTracking()
            .Where(f => f.SesionCajaPosId == sesionId && f.Estado == "EMITIDA")
            .Select(f => new { f.Id, f.Total })
            .ToListAsync(cancellationToken);
        var facturaIds = facturas.Select(f => f.Id).ToList();

        var pagos = facturaIds.Count == 0
            ? new List<FormaPagoVentum>()
            : await _db.FormaPagoVenta.AsNoTracking()
                .Where(p => facturaIds.Contains(p.FacturaId))
                .ToListAsync(cancellationToken);

        decimal Neto(FormaPagoVentum pago) =>
            pago.FormaPago == "EFECTIVO" ? pago.Monto - (pago.VueltoEntregado ?? 0m) : pago.Monto;

        var movimientosCaja = await _db.MovimientoCajaPos.AsNoTracking()
            .Where(m => m.SesionCajaPosId == sesionId)
            .ToListAsync(cancellationToken);
        var ajusteCaja = movimientosCaja.Sum(m => (m.Tipo ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "INGRESO" or "ENTRADA" => m.Monto,
            "RETIRO" or "SALIDA" => -m.Monto,
            _ => 0m
        });

        return (
            facturas.Sum(f => f.Total),
            pagos.Where(p => p.FormaPago == "EFECTIVO").Sum(Neto),
            pagos.Where(p => p.FormaPago == "TRANSFERMOVIL").Sum(p => p.Monto),
            pagos.Where(p => p.FormaPago == "ENZONA").Sum(p => p.Monto),
            pagos.Where(p => p.FormaPago is not "EFECTIVO" and not "TRANSFERMOVIL" and not "ENZONA").Sum(p => p.Monto),
            facturas.Count,
            ajusteCaja);
    }

    // Cierra la sesión y contabiliza la diferencia de arqueo de forma atómica: la transacción
    // externa hace que el asiento (CreateEntryAsync reusa la transacción activa), el enlace
    // AsientoCierreId y el cierre se persistan juntos; si el asiento falla, la sesión queda
    // ABIERTA y el cajero puede reintentar.
    private async Task<Guid> ContabilizarYGuardarCierreAsync(SesionCajaPo session, decimal diferencia, CancellationToken cancellationToken)
    {
        // Se une a la transacción ambiente del cierre (P1.4) si el llamador ya abrió una.
        var ownsTransaction = _db.Database.CurrentTransaction == null;
        await using var transaction = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            var res = await _arqueo.ContabilizarAsync(session.Id, session.CajaId, session.CajeroId, diferencia, session.FechaCierre, cancellationToken);
            if (!res.Succeeded || res.Entry is null)
            {
                if (ownsTransaction) await transaction!.RollbackAsync(cancellationToken);
                return Guid.Empty;
            }

            session.AsientoCierreId = res.Entry.Id;
            session.Estado = "CERRADA";
            await _db.SaveChangesAsync(cancellationToken);
            if (ownsTransaction) await transaction!.CommitAsync(cancellationToken);
            return res.Entry.Id;
        }
        catch
        {
            if (ownsTransaction) await transaction!.RollbackAsync(cancellationToken);
            return Guid.Empty;
        }
    }

    private static SesionCajaPosDto Map(SesionCajaPo x) => new()
    {
        Id = x.Id, CajaId = x.CajaId, DispositivoPosId = x.DispositivoPosId, CajeroId = x.CajeroId, FechaApertura = x.FechaApertura,
        FechaCierre = x.FechaCierre, MontoApertura = x.MontoApertura, MontoCierreDeclarado = x.MontoCierreDeclarado,
        MontoCierreSistema = x.MontoCierreSistema, TotalVentas = x.TotalVentas, TotalEfectivo = x.TotalEfectivo,
        TotalTransfermovil = x.TotalTransfermovil, TotalEnzona = x.TotalEnzona, TotalOtrosMedios = x.TotalOtrosMedios,
        CantidadFacturas = x.CantidadFacturas, Estado = x.Estado
    };
}