using Microsoft.EntityFrameworkCore;
using VERCOM.Models;

namespace VERCOM.Services;

/// <summary>
/// Recálculo conciliado de los totales de una sesión de caja POS (P1.4) compartido por el
/// cierre del API (`PosCajaService`) y el cierre web del ERP (`PosService`): totales desde
/// los pagos de las facturas EMITIDAS de la sesión (efectivo neto de vuelto, mismo criterio
/// que los contadores al procesar) más los movimientos de caja de la sesión
/// (INGRESO/ENTRADA suman, RETIRO/SALIDA restan; la tabla hoy no tiene escritores).
/// </summary>
internal static class TotalesSesionPos
{
    public static async Task<(decimal TotalVentas, decimal TotalEfectivo, decimal TotalTransfermovil, decimal TotalEnzona, decimal TotalOtros, int CantidadFacturas, decimal AjusteCaja)> RecalcularAsync(
        AppDbContext db, Guid sesionId, CancellationToken cancellationToken)
    {
        var facturas = await db.FacturaVenta.AsNoTracking()
            .Where(f => f.SesionCajaPosId == sesionId && f.Estado == "EMITIDA")
            .Select(f => new { f.Id, f.Total })
            .ToListAsync(cancellationToken);
        var facturaIds = facturas.Select(f => f.Id).ToList();

        var pagos = facturaIds.Count == 0
            ? new List<FormaPagoVentum>()
            : await db.FormaPagoVenta.AsNoTracking()
                .Where(p => facturaIds.Contains(p.FacturaId))
                .ToListAsync(cancellationToken);

        decimal Neto(FormaPagoVentum pago) =>
            pago.FormaPago == "EFECTIVO" ? pago.Monto - (pago.VueltoEntregado ?? 0m) : pago.Monto;

        var movimientosCaja = await db.MovimientoCajaPos.AsNoTracking()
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
}
