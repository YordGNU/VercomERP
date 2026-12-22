using Microsoft.EntityFrameworkCore;
using VERCOM.Models;

namespace VERCOM.Services;

public class PosSyncBackgroundWorker : BackgroundService
{
    // S6: un conflicto que el servicio no puede resolver solo (numeración fuera del
    // bloque del dispositivo, sin bloque, sesión cerrada...) dejaba la venta PENDIENTE
    // para siempre, reintentada en cada barrido y bloqueando el cierre de caja en el
    // servidor. Se reintenta unos barridos por si un administrador lo corrige (asignar
    // el bloque, crear la fila de existencia) y después se marca ERROR con el motivo,
    // visible para el operador y sin bloquear el cierre.
    private const int MaxIntentosPorConflicto = 10;

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<PosSyncBackgroundWorker> _logger;

    public PosSyncBackgroundWorker(IServiceProvider serviceProvider, ILogger<PosSyncBackgroundWorker> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Iniciando Worker de Sincronización POS...");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingSalesAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error en el ciclo del Worker POS.");
            }

            // Esperar 30 segundos entre barridos
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private async Task ProcessPendingSalesAsync(CancellationToken ct)
    {
        using var scope = _serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var pendingList = await context.PosVentaPendientes
            .IgnoreQueryFilters()
            .Where(p => p.Estado == "PENDIENTE")
            .OrderBy(p => p.FechaRecibidoServidor)
            .Take(20) // Procesar en lotes de 20
            .ToListAsync(ct);

        if (!pendingList.Any()) return;

        foreach (var pending in pendingList)
        {
            // Un contexto por venta: un intento fallido (interbloqueo, existencia insuficiente)
            // deja la factura y el movimiento a medio añadir en el ChangeTracker y, al compartir
            // contexto, las siguientes ventas del lote se rechazarían como "numeración duplicada".
            using var itemScope = _serviceProvider.CreateScope();
            var itemContext = itemScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var item = await itemContext.PosVentaPendientes.IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => p.Id == pending.Id, ct);
            if (item is null || item.Estado != "PENDIENTE") continue;

            try
            {
                await ProcesarPendienteAsync(itemContext, itemScope.ServiceProvider, item, ct);
            }
            catch (Exception ex)
            {
                // Una fila venenosa (FK rota, número duplicado, cuenta contable sin resolver...)
                // no debe abortar el barrido completo: se marca ERROR —visible para el operador
                // y sin reintento infinito— y el resto del lote sigue procesándose.
                _logger.LogError(ex, "POS: falló el procesamiento de la venta pendiente {PendienteId}.", item.Id);
                await MarcarErrorAsync(itemContext, item, ex.Message, ct);
            }
        }
    }

    private async Task ProcesarPendienteAsync(AppDbContext context, IServiceProvider services, PosVentaPendiente pending, CancellationToken ct)
    {
        // Se procesa con la MISMA implementación que usa la API JWT
        // (/api/pos/sincronizacion/ventas/{dispositivo}/{clave}/procesar): una sola ruta de
        // facturación, inventario y contabilidad. El worker es la red de seguridad para los
        // terminales que quedaron offline y nunca llamaron a /procesar.
        var syncService = services.GetRequiredService<PosSincronizacionService>();

        var result = await syncService.ProcesarAsync(pending.DispositivoPosId, pending.IdempotencyKey, ct);

        if (result.Conflict)
        {
            // Conflicto = no facturable ahora mismo. Puede ser transitorio (carrera
            // worker-vs-API con 1205 agotado) o permanente (fuera de rango, sin bloque,
            // sesión cerrada): en ambos casos se deja PENDIENTE para el siguiente
            // barrido contando el intento y conservando el motivo; al agotar los
            // intentos pasa a ERROR para no bloquear la cola ni el cierre (S6). Sin
            // motivo (la fila ya salió de PENDIENTE por otra vía) no se toca.
            if (result.Error is null || pending.Estado != "PENDIENTE") return;

            pending.IntentosProcesamiento++;
            pending.MensajeError = result.Error;
            if (pending.IntentosProcesamiento >= MaxIntentosPorConflicto)
            {
                pending.Estado = "ERROR";
                _logger.LogWarning(
                    "POS: venta pendiente {PendienteId} en ERROR tras {Intentos} intentos por conflicto: {Error}",
                    pending.Id, pending.IntentosProcesamiento, result.Error);
            }
            await context.SaveChangesAsync(ct);
            return;
        }

        if (result.Error is not null)
        {
            // El servicio no persiste nada en caso de error de validación; se marca aquí para
            // no reprocesarla sin fin (poison). El reintento del dispositivo por JWT sigue
            // siendo la ruta normal.
            if (pending.Estado != "ERROR")
            {
                pending.Estado = "ERROR";
                pending.IntentosProcesamiento++;
            }
            pending.MensajeError = result.Error;
            await context.SaveChangesAsync(ct);
        }
    }

    // Marca la venta pendiente como ERROR sin arrastrar entidades a medias del intento
    // fallido, de modo que el error quede registrado aunque la fila sea irrecuperable.
    private async Task MarcarErrorAsync(AppDbContext context, PosVentaPendiente pending, string mensaje, CancellationToken ct)
    {
        foreach (var entry in context.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
            entry.State = EntityState.Detached;

        pending.Estado = "ERROR";
        pending.MensajeError = mensaje;
        pending.IntentosProcesamiento++;

        try
        {
            await context.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "POS: tampoco se pudo marcar como ERROR la venta pendiente {PendienteId}.", pending.Id);
        }
    }
}
