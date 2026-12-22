namespace VERCOM.Services;

/// <summary>
/// P2-S4: la fecha de la venta/movimiento la pone el terminal, pero una fecha
/// futura imposible delata un reloj desviado. Si lo enviado supera en más de 2 h
/// al momento en que el servidor lo recibió, se usa la hora del servidor y se
/// reporta el clamp para loguearlo. Hacia atrás no se clampea: una venta offline
/// legítima también llega vieja, y corregirla falsificaría el hecho.
/// </summary>
internal static class PosFechaGuard
{
    private static readonly TimeSpan ToleranciaFutura = TimeSpan.FromHours(2);

    public static (DateTimeOffset Fecha, bool Clampada) Aplicar(DateTimeOffset enviada, DateTimeOffset recibidoEn)
    {
        if (enviada == default) return (recibidoEn, false);
        return enviada > recibidoEn + ToleranciaFutura
            ? (recibidoEn, true)
            : (enviada, false);
    }
}
