using System.Data;
using Microsoft.EntityFrameworkCore;
using VERCOM.DTOs;
using VERCOM.Models;
using VERCOM.Security;

namespace VERCOM.Services;

/// <summary>
/// P0.4: escritura POS de productos e inventario.
///
/// Alta de productos: el UUID local del terminal se usa como Id del producto; así el
/// reenvío es idempotente sin tablas extra y InventoryService no puede usarse tal cual
/// porque reasigna el Id. Un código ya existente con otro UUID es 409.
///
/// Movimientos: se aplican igual que las ventas POS (transacción SERIALIZABLE,
/// existencia bloqueada y actualizada en la misma transacción, asiento de costo
/// best-effort que no tumba el movimiento si faltan cuentas) en vez de
/// ProcessMovementAsync, que revierte el stock si la contabilidad falla. El UUID local
/// es el Id del movimiento y la referencia externa (POS_INVENTARIO), así reenviar no
/// duplica existencias.
/// </summary>
public sealed class PosInventarioService
{
    private readonly AppDbContext _db;
    private readonly IInventoryService _inventory;
    private readonly IEntidadProvider _entidad;
    private readonly ILogger<PosInventarioService> _logger;

    public PosInventarioService(AppDbContext db, IInventoryService inventory,
        IEntidadProvider entidad, ILogger<PosInventarioService> logger)
    {
        _db = db;
        _inventory = inventory;
        _entidad = entidad;
        _logger = logger;
    }

    private Guid? UsuarioSolicitante()
    {
        var id = _entidad.CurrentUsuarioId;
        return id == Guid.Empty ? null : id;
    }

    // ─── Alta de productos ────────────────────────────────────────────────────

    public async Task<(ProductoCreadoPosDto? Result, string? Error, bool Conflict, bool Duplicado)> CrearProductoAsync(
        Guid entidadId, CrearProductoPosRequest request, CancellationToken cancellationToken)
    {
        if (request.UuidLocal == Guid.Empty)
            return (null, "uuidLocal es obligatorio para crear el producto.", false, false);

        var codigo = request.Codigo?.Trim() ?? string.Empty;
        var nombre = request.Nombre?.Trim() ?? string.Empty;
        if (codigo.Length == 0 || codigo.Length > 30)
            return (null, "El código del producto es obligatorio (máx. 30 caracteres).", false, false);
        if (nombre.Length == 0 || nombre.Length > 200)
            return (null, "El nombre del producto es obligatorio (máx. 200 caracteres).", false, false);
        if (request.Precio is < 0)
            return (null, "El precio de venta no puede ser negativo.", false, false);
        if (!string.IsNullOrWhiteSpace(request.CodigoBarras) && request.CodigoBarras.Trim().Length > 50)
            return (null, "El código de barras supera los 50 caracteres.", false, false);

        var tipo = string.IsNullOrWhiteSpace(request.Tipo) ? "MERCANCIA" : request.Tipo.Trim().ToUpperInvariant();
        if (tipo is not ("MATERIA_PRIMA" or "EN_PROCESO" or "TERMINADO" or "SERVICIO" or "MERCANCIA"))
            return (null, $"El tipo de producto '{tipo}' no está permitido.", false, false);

        if (request.DispositivoPosId is Guid dispositivoId && dispositivoId != Guid.Empty)
        {
            var device = await _db.DispositivoPos.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == dispositivoId, cancellationToken);
            if (device is null || device.EntidadId != entidadId)
                return (null, "Dispositivo POS no encontrado en esta entidad.", true, false);
        }

        var existente = await _db.Productos.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.UuidLocal, cancellationToken);
        if (existente is not null)
        {
            if (existente.EntidadId != entidadId)
                return (null, "Ya existe un producto con ese identificador en otra entidad.", true, false);

            // Edición remota: el mismo uuidLocal con datos nuevos actualiza el producto
            // (el terminal lo reenvía cuando edita datos maestros en local). Un código
            // que ya pertenece a otro producto sigue siendo 409.
            if (!string.Equals(existente.Codigo, codigo, StringComparison.Ordinal))
            {
                var otroConCodigo = await _db.Productos.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(x => x.EntidadId == entidadId && x.Codigo == codigo && x.Id != request.UuidLocal, cancellationToken);
                if (otroConCodigo is not null)
                    return (null,
                        $"Ya existe un producto con el código '{codigo}' en esta entidad ({otroConCodigo.Nombre}, id {otroConCodigo.Id}).",
                        true, false);
            }

            var aActualizar = await _db.Productos.IgnoreQueryFilters()
                .FirstOrDefaultAsync(x => x.Id == request.UuidLocal, cancellationToken);
            if (aActualizar is null)
                return (MapProducto(existente, duplicado: true), null, false, true);

            aActualizar.Codigo = codigo;
            aActualizar.CodigoBarras = string.IsNullOrWhiteSpace(request.CodigoBarras) ? null : request.CodigoBarras.Trim();
            aActualizar.Nombre = nombre;
            aActualizar.Descripcion = string.IsNullOrWhiteSpace(request.Descripcion) ? null : request.Descripcion.Trim();
            aActualizar.UnidadMedidaId = await ResolverUnidadAsync(request, cancellationToken);
            aActualizar.Tipo = tipo;
            aActualizar.PrecioVentaActual = request.Precio;
            if (request.Activo is { } activo) aActualizar.Activo = activo;
            aActualizar.ActualizadoEn = DateTimeOffset.UtcNow;
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                return (MapProducto(aActualizar, duplicado: true, actualizado: true), null, false, true);
            }
            catch (DbUpdateException)
            {
                _db.Entry(aActualizar).State = EntityState.Detached;
                var otroConCodigo = await _db.Productos.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(x => x.EntidadId == entidadId && x.Codigo == codigo && x.Id != request.UuidLocal, cancellationToken);
                if (otroConCodigo is not null)
                    return (null,
                        $"Ya existe un producto con el código '{codigo}' en esta entidad ({otroConCodigo.Nombre}, id {otroConCodigo.Id}).",
                        true, false);
                return (null, "No se pudo actualizar el producto.", false, false);
            }
        }

        var porCodigo = await _db.Productos.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(x => x.EntidadId == entidadId && x.Codigo == codigo, cancellationToken);
        if (porCodigo is not null)
            return (null,
                $"Ya existe un producto con el código '{codigo}' en esta entidad ({porCodigo.Nombre}, id {porCodigo.Id}).",
                true, false);

        var unidadId = await ResolverUnidadAsync(request, cancellationToken);
        var ahora = DateTimeOffset.UtcNow;
        var producto = new Producto
        {
            Id = request.UuidLocal,
            EntidadId = entidadId,
            Codigo = codigo,
            CodigoBarras = string.IsNullOrWhiteSpace(request.CodigoBarras) ? null : request.CodigoBarras.Trim(),
            Nombre = nombre,
            Descripcion = string.IsNullOrWhiteSpace(request.Descripcion) ? null : request.Descripcion.Trim(),
            UnidadMedidaId = unidadId,
            Tipo = tipo,
            PrecioVentaActual = request.Precio,
            AplicaImpuestoVentas = true,
            Activo = request.Activo ?? true,
            CreadoEn = ahora,
            ActualizadoEn = ahora
        };
        _db.Productos.Add(producto);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return (MapProducto(producto, duplicado: false), null, false, false);
        }
        catch (DbUpdateException)
        {
            // Carrera: otro envío creó el mismo producto (por Id o por código) entre la
            // comprobación y el guardado. Se descarta la fila fallida y se relee.
            _db.Entry(producto).State = EntityState.Detached;

            var concurrente = await _db.Productos.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == request.UuidLocal, cancellationToken);
            if (concurrente is not null && concurrente.EntidadId == entidadId)
                return (MapProducto(concurrente, duplicado: true), null, false, true);

            var codigoReleido = await _db.Productos.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(x => x.EntidadId == entidadId && x.Codigo == codigo, cancellationToken);
            if (codigoReleido is not null)
                return (null,
                    $"Ya existe un producto con el código '{codigo}' en esta entidad ({codigoReleido.Nombre}, id {codigoReleido.Id}).",
                    true, false);

            return (null, "No se pudo crear el producto.", false, false);
        }
    }

    /// <summary>
    /// Resuelve la unidad del servidor: primero el id si el terminal lo envía y existe;
    /// si no, la clave del terminal (U, Kg, L, Pqt…) mapeada a los códigos del ERP
    /// (UN, KG, L, PQT). Sin correspondencia cae a la primera unidad del catálogo.
    /// </summary>
    private async Task<int> ResolverUnidadAsync(CrearProductoPosRequest request, CancellationToken cancellationToken)
    {
        if (request.UnidadMedidaId is > 0
            && await _db.UnidadMedida.AnyAsync(u => u.Id == request.UnidadMedidaId.Value, cancellationToken))
            return request.UnidadMedidaId.Value;

        var clave = (request.UnidadMedida ?? string.Empty).Trim().ToUpperInvariant();
        var candidatos = clave switch
        {
            "U" or "UND" or "UNID" or "UNIDAD" or "UNIDADES" or "UN" => new[] { "UN" },
            "KG" or "KGS" or "KILOGRAMO" or "KILOGRAMOS" => new[] { "KG" },
            "L" or "LT" or "LITRO" or "LITROS" => new[] { "L" },
            "PQT" or "PAQUETE" or "PAQUETES" => new[] { "PQT" },
            _ when clave.Length > 0 => new[] { clave },
            _ => Array.Empty<string>()
        };

        foreach (var candidata in candidatos)
        {
            var unidad = await _db.UnidadMedida.AsNoTracking()
                .FirstOrDefaultAsync(u => u.Codigo == candidata, cancellationToken);
            if (unidad is not null) return unidad.Id;
        }

        return await _db.UnidadMedida.AsNoTracking()
            .OrderBy(u => u.Id).Select(u => (int?)u.Id)
            .FirstOrDefaultAsync(cancellationToken) ?? 1;
    }

    private static ProductoCreadoPosDto MapProducto(Producto producto, bool duplicado, bool actualizado = false) => new()
    {
        Id = producto.Id,
        ServerId = producto.Id,
        UuidLocal = producto.Id,
        Codigo = producto.Codigo,
        Duplicado = duplicado,
        Actualizado = actualizado
    };

    // ─── Movimientos de inventario ────────────────────────────────────────────

    private static string? CodigoServidor(string tipoPos) => tipoPos switch
    {
        "ENTRADA" or "RECEPCION" => "RECEPCION",
        "MERMA" or "DEVOLUCION_ALMACEN" or "AJUSTE_NEGATIVO" => "AJUSTE_NEGATIVO",
        "DEVOLUCION_CLIENTE" or "DEVOLUCION_ENTRADA" => "DEVOLUCION_ENTRADA",
        "AJUSTE_INVENTARIO" or "AJUSTE_POSITIVO" => "AJUSTE_POSITIVO",
        _ => null
    };

    public async Task<(MovimientoInventarioPosDto? Result, string? Error, bool Conflict, bool Duplicado)> RegistrarMovimientoAsync(
        Guid entidadId, MovimientoInventarioPosRequest request, CancellationToken cancellationToken)
    {
        if (request.UuidLocal == Guid.Empty)
            return (null, "uuidLocal es obligatorio para registrar el movimiento.", false, false);
        if (request.DispositivoPosId == Guid.Empty)
            return (null, "dispositivoPosId es obligatorio para registrar el movimiento.", false, false);

        var tipoPos = (request.Tipo ?? string.Empty).Trim().ToUpperInvariant();
        var codigoServidor = CodigoServidor(tipoPos);
        if (codigoServidor is null)
            return (null, $"Tipo de movimiento POS no soportado: '{tipoPos}'.", false, false);
        if (request.Cantidad <= 0)
            return (null, "La cantidad del movimiento debe ser mayor que cero.", false, false);
        if (request.CostoUnitario is < 0)
            return (null, "El costo unitario no puede ser negativo.", false, false);
        if (request.ProductoId == Guid.Empty)
            return (null, "productoId es obligatorio.", false, false);

        var device = await _db.DispositivoPos.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.DispositivoPosId, cancellationToken);
        if (device is null || device.EntidadId != entidadId)
            return (null, "Dispositivo POS no encontrado en esta entidad.", true, false);

        var almacenId = request.AlmacenId is Guid a && a != Guid.Empty ? a : device.AlmacenId;
        if (almacenId != device.AlmacenId)
            return (null, "El almacén del movimiento no coincide con el asignado al dispositivo POS.", true, false);
        var almacenValido = await _db.Almacens.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.Id == almacenId && x.EntidadId == device.EntidadId && x.Activo, cancellationToken);
        if (!almacenValido)
            return (null, "El almacén no existe, está inactivo o pertenece a otra entidad.", false, false);

        var producto = await _db.Productos.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.ProductoId, cancellationToken);
        if (producto is null || producto.EntidadId != device.EntidadId)
            return (null, "Producto no encontrado en la entidad del dispositivo.", true, false);
        if (!producto.Activo)
            return (null, $"El producto {producto.Nombre} ({producto.Codigo}) está inactivo.", false, false);

        var existente = await BuscarMovimientoAsync(request.UuidLocal, device.Id, cancellationToken);
        if (existente is not null)
        {
            if (existente.DispositivoPosId != device.Id || existente.EntidadId != device.EntidadId)
                return (null, "Ya existe un movimiento con ese uuid en otro dispositivo.", true, false);
            return (await MapMovimientoAsync(existente, duplicado: true, cancellationToken), null, false, true);
        }

        var esSalida = codigoServidor == "AJUSTE_NEGATIVO";
        var tipoMovimientoId = await _inventory.EnsureMovementTypeAsync(codigoServidor);
        var ahora = DateTimeOffset.UtcNow;
        var fechaEnviada = request.Fecha is { } f && f != default ? f : ahora;
        var (fecha, fechaClampada) = PosFechaGuard.Aplicar(fechaEnviada, ahora);
        if (fechaClampada)
            _logger.LogWarning(
                "POS inventario: fecha del movimiento {Movimiento} fuera de rango (enviada {Enviada}); se usa la hora del servidor.",
                request.UuidLocal, fechaEnviada);

        var ownsTransaction = _db.Database.CurrentTransaction == null;
        var transaction = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;
        try
        {
            // Bloquea la fila de existencia (mismo criterio que InventoryService) para
            // que dos terminales no descuenten sobre la misma foto.
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM inventario.existencia WITH (UPDLOCK, HOLDLOCK, ROWLOCK) WHERE almacen_id = {almacenId} AND producto_id = {request.ProductoId}",
                cancellationToken);

            var existencia = await _db.Existencia
                .FirstOrDefaultAsync(e => e.AlmacenId == almacenId && e.ProductoId == request.ProductoId, cancellationToken);

            decimal costoDetalle;
            if (esSalida)
            {
                if (existencia is null)
                {
                    if (ownsTransaction) await transaction!.RollbackAsync(cancellationToken);
                    return (null,
                        $"Sin existencia registrada para {producto.Nombre} ({producto.Codigo}) en el almacén del terminal.",
                        true, false);
                }
                if (existencia.Cantidad < request.Cantidad)
                {
                    var disponible = existencia.Cantidad;
                    if (ownsTransaction) await transaction!.RollbackAsync(cancellationToken);
                    return (null,
                        $"Stock insuficiente. Disponible: {disponible:0.##}, solicitado: {request.Cantidad:0.##} ({producto.Codigo}).",
                        true, false);
                }
                costoDetalle = existencia.CostoPromedio;
                existencia.Cantidad -= request.Cantidad;
                existencia.ActualizadoEn = ahora;
            }
            else
            {
                var costoEntrada = request.CostoUnitario ?? 0m;
                if (existencia is null)
                {
                    existencia = new Existencium
                    {
                        Id = Guid.NewGuid(),
                        AlmacenId = almacenId,
                        ProductoId = request.ProductoId,
                        Cantidad = 0m,
                        CostoPromedio = costoEntrada,
                        StockMinimo = 0m,
                        ActualizadoEn = ahora
                    };
                    _db.Existencia.Add(existencia);
                }
                else if (costoEntrada > 0)
                {
                    // PPP (RF-32), igual que InventoryService.UpdateStockAsync.
                    var totalCantidad = existencia.Cantidad + request.Cantidad;
                    existencia.CostoPromedio = totalCantidad > 0
                        ? (existencia.Cantidad * existencia.CostoPromedio + request.Cantidad * costoEntrada) / totalCantidad
                        : costoEntrada;
                }
                existencia.Cantidad += request.Cantidad;
                existencia.ActualizadoEn = ahora;
                costoDetalle = costoEntrada;
            }

            var movimiento = new MovimientoInventario
            {
                Id = request.UuidLocal,
                EntidadId = device.EntidadId,
                TipoMovimientoId = tipoMovimientoId,
                NumeroDocumento = $"POS-{request.UuidLocal:N}"[..20],
                AlmacenOrigenId = esSalida ? almacenId : null,
                AlmacenDestinoId = esSalida ? null : almacenId,
                Fecha = fecha,
                ReferenciaExternaTipo = "POS_INVENTARIO",
                ReferenciaExternaId = request.UuidLocal,
                Canal = "POS",
                DispositivoPosId = device.Id,
                Observaciones = string.IsNullOrWhiteSpace(request.Nota) ? null : request.Nota.Trim(),
                CreadoPor = UsuarioSolicitante(),
                CreadoEn = ahora
            };
            movimiento.MovimientoInventarioDetalles.Add(new MovimientoInventarioDetalle
            {
                Id = Guid.NewGuid(),
                MovimientoId = request.UuidLocal,
                ProductoId = request.ProductoId,
                Cantidad = request.Cantidad,
                CostoUnitario = costoDetalle
            });
            _db.MovimientoInventarios.Add(movimiento);

            // Asiento best-effort, como en las ventas POS: si faltan cuentas o costo,
            // el movimiento queda registrado sin asiento en vez de revertir el stock.
            try
            {
                await _inventory.GenerateAccountingEntryForExistingMovementAsync(movimiento, cancellationToken);
            }
            catch (InvalidOperationException ex)
            {
                foreach (var huerfano in _db.ChangeTracker.Entries<AsientoContable>()
                    .Where(e => e.State == EntityState.Added && e.Entity.DocumentoOrigenId == movimiento.Id).ToList())
                    huerfano.State = EntityState.Detached;

                movimiento.AsientoId = null;
                _logger.LogWarning(ex,
                    "POS inventario: no se pudo contabilizar el movimiento {Movimiento} ({Tipo}); queda sin asiento.",
                    movimiento.Id, codigoServidor);
            }

            await _db.SaveChangesAsync(cancellationToken);
            if (ownsTransaction) await transaction!.CommitAsync(cancellationToken);

            return (await MapMovimientoAsync(movimiento, duplicado: false, cancellationToken), null, false, false);
        }
        catch (DbUpdateException)
        {
            if (ownsTransaction) await transaction!.RollbackAsync(cancellationToken);
            await RevertirCambiosFallidosAsync(cancellationToken);

            var concurrente = await BuscarMovimientoAsync(request.UuidLocal, device.Id, cancellationToken);
            if (concurrente is not null && concurrente.DispositivoPosId == device.Id)
                return (await MapMovimientoAsync(concurrente, duplicado: true, cancellationToken), null, false, true);

            return (null, $"No se pudo registrar el movimiento de inventario ({tipoPos}).", false, false);
        }
        catch
        {
            if (ownsTransaction) await transaction!.RollbackAsync(cancellationToken);
            throw;
        }
        finally
        {
            if (transaction != null) await transaction.DisposeAsync();
        }
    }

    private async Task<MovimientoInventario?> BuscarMovimientoAsync(Guid uuidLocal, Guid dispositivoId, CancellationToken cancellationToken) =>
        await _db.MovimientoInventarios.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == uuidLocal
                || (m.DispositivoPosId == dispositivoId
                    && m.ReferenciaExternaTipo == "POS_INVENTARIO"
                    && m.ReferenciaExternaId == uuidLocal), cancellationToken);

    private async Task<MovimientoInventarioPosDto> MapMovimientoAsync(MovimientoInventario movimiento, bool duplicado, CancellationToken cancellationToken)
    {
        var tipo = await _db.TipoMovimientos.AsNoTracking()
            .Where(t => t.Id == movimiento.TipoMovimientoId)
            .Select(t => t.Codigo)
            .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;
        return new MovimientoInventarioPosDto
        {
            Id = movimiento.Id,
            UuidLocal = movimiento.Id,
            NumeroDocumento = movimiento.NumeroDocumento,
            Tipo = tipo,
            Duplicado = duplicado
        };
    }

    // Tras un SaveChanges fallido el contexto queda sucio (mismo cuidado que en
    // PosSincronizacionService): se descartan los Added y se recarga lo modificado
    // para que una lectura posterior no arrastre cambios a medias.
    private async Task RevertirCambiosFallidosAsync(CancellationToken cancellationToken)
    {
        foreach (var entrada in _db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
            entrada.State = EntityState.Detached;

        foreach (var entrada in _db.ChangeTracker.Entries().Where(e => e.State == EntityState.Modified).ToList())
            await entrada.ReloadAsync(cancellationToken);
    }
}
