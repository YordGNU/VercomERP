using System.Text.Json;

namespace VERCOM.DTOs;

public sealed class PosLoginRequest
{
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public Guid? SucursalId { get; init; }
}

public sealed class PosLoginResponse
{
    public string AccessToken { get; init; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; init; }
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string NombreCompleto { get; init; } = string.Empty;
    public Guid EntidadId { get; init; }
    public Guid? SucursalId { get; init; }
    public IReadOnlyList<string> Roles { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Permisos { get; init; } = Array.Empty<string>();
}

public sealed class PosProductoDto
{
    public Guid Id { get; init; }
    public string Codigo { get; init; } = null!;
    public string? CodigoBarras { get; init; }
    public string Nombre { get; init; } = null!;
    public string? Descripcion { get; init; }
    public Guid? FamiliaId { get; init; }
    public int UnidadMedidaId { get; init; }
    public decimal? PrecioVentaActual { get; set; }
    public bool AplicaImpuestoVentas { get; init; }
    public decimal Stock { get; init; }
    public decimal StockMinimo { get; init; }
    public DateTimeOffset ActualizadoEn { get; init; }
}

public sealed class PosDispositivoDto
{
    public Guid Id { get; init; }
    public string Codigo { get; init; } = null!;
    public string Nombre { get; init; } = null!;
    public Guid SucursalId { get; init; }
    public Guid AlmacenId { get; init; }
    public string? AlmacenNombre { get; init; }
}

public sealed class AbrirSesionCajaPosRequest
{
    public Guid DispositivoPosId { get; init; }
    public Guid CajeroId { get; init; }
    public decimal MontoApertura { get; init; }
}

public sealed class CerrarSesionCajaPosRequest
{
    public decimal MontoCierreDeclarado { get; init; }
}

public sealed class SesionCajaPosDto
{
    public Guid Id { get; init; }
    public Guid CajaId { get; init; }
    public Guid DispositivoPosId { get; init; }
    public Guid CajeroId { get; init; }
    public DateTimeOffset FechaApertura { get; init; }
    public DateTimeOffset? FechaCierre { get; init; }
    public decimal MontoApertura { get; init; }
    public decimal? MontoCierreDeclarado { get; init; }
    public decimal? MontoCierreSistema { get; init; }
    public decimal TotalVentas { get; init; }
    public decimal TotalEfectivo { get; init; }
    public decimal TotalTransfermovil { get; init; }
    public decimal TotalEnzona { get; init; }
    public decimal TotalOtrosMedios { get; init; }
    public int CantidadFacturas { get; init; }
    public string Estado { get; init; } = string.Empty;
}

public sealed class RecibirVentaPosRequest
{
    public Guid DispositivoPosId { get; init; }
    public Guid SesionCajaPosId { get; init; }
    public string IdempotencyKey { get; init; } = string.Empty;
    public DateTimeOffset FechaVentaLocal { get; init; }
    public JsonElement Venta { get; init; }
}

public sealed class VentaPosPendienteDto
{
    public Guid Id { get; init; }
    public string IdempotencyKey { get; init; } = string.Empty;
    public string Estado { get; init; } = string.Empty;
    public Guid? FacturaId { get; init; }
    public string? MensajeError { get; init; }
    public DateTimeOffset FechaRecibidoServidor { get; init; }
    public Guid SesionCajaPosId { get; init; }
}

public sealed class VentaPosPayload
{
    public Guid EntidadId { get; init; }
    public Guid SucursalId { get; init; }
    public Guid ClienteId { get; init; }
    public Guid AlmacenId { get; init; }
    public int TipoMovimientoId { get; init; }
    public string NumeroFactura { get; init; } = string.Empty;
    public string Serie { get; init; } = "A";
    public DateTimeOffset Fecha { get; init; }
    public string Moneda { get; init; } = "CUP";
    public List<VentaPosLineaPayload> Lineas { get; init; } = new();
    public List<VentaPosPagoPayload> Pagos { get; init; } = new();
}

public sealed class VentaPosLineaPayload
{
    public Guid ProductoId { get; init; }
    public decimal Cantidad { get; init; }
    public decimal PrecioUnitario { get; init; }
    public decimal DescuentoPorcentaje { get; init; }
    public decimal ImpuestoPorcentaje { get; init; }
}

public sealed class VentaPosPagoPayload
{
    public string FormaPago { get; init; } = string.Empty;
    public decimal Monto { get; init; }
    public string? ReferenciaExterna { get; init; }
    public decimal? VueltoEntregado { get; init; }
}

public sealed class PosPermisoDto
{
    public int Id { get; init; }
    public string Codigo { get; init; } = null!;
    public string Modulo { get; init; } = null!;
    public string Descripcion { get; init; } = null!;
}

public sealed class PosRolDto
{
    public int Id { get; init; }
    public string Codigo { get; init; } = null!;
    public string Nombre { get; init; } = null!;
    public string? Descripcion { get; init; }
    public bool EsSistema { get; init; }
    public IReadOnlyList<int> PermisoIds { get; init; } = Array.Empty<int>();
}

public sealed class PosUsuarioDto
{
    public Guid Id { get; init; }
    public Guid EntidadId { get; init; }
    public Guid? SucursalId { get; init; }
    public string NombreUsuario { get; init; } = null!;
    public string NombreCompleto { get; init; } = null!;
    public string? Email { get; init; }
    public bool Activo { get; init; }
    public IReadOnlyList<int> RolIds { get; init; } = Array.Empty<int>();
}

public sealed class PosUsuarioRolDto
{
    public Guid UsuarioId { get; init; }
    public int RolId { get; init; }
    public Guid SucursalId { get; init; }
}

public sealed class PosRolPermisoDto
{
    public int RolId { get; init; }
    public int PermisoId { get; init; }
}

public sealed class PosRbacSnapshotDto
{
    public IReadOnlyList<PosRolDto> Roles { get; init; } = Array.Empty<PosRolDto>();
    public IReadOnlyList<PosPermisoDto> Permisos { get; init; } = Array.Empty<PosPermisoDto>();
    public IReadOnlyList<PosUsuarioDto> Usuarios { get; init; } = Array.Empty<PosUsuarioDto>();
    public IReadOnlyList<PosUsuarioRolDto> UsuarioRoles { get; init; } = Array.Empty<PosUsuarioRolDto>();
    public IReadOnlyList<PosRolPermisoDto> RolPermisos { get; init; } = Array.Empty<PosRolPermisoDto>();
}

public sealed class DispositivoConfigRequest
{
    public string IdentificadorHardware { get; init; } = string.Empty;
}

public sealed class DispositivoConfigDto
{
    public Guid EntidadId { get; init; }
    public string EntidadNombre { get; init; } = string.Empty;
    public string EntidadNit { get; init; } = string.Empty;
    public string EntidadDireccion { get; init; } = string.Empty;
    public string EntidadTelefono { get; init; } = string.Empty;
    public string? EntidadEmail { get; init; }
    public string MonedaBase { get; init; } = "CUP";
    public Guid SucursalId { get; init; }
    public string SucursalNombre { get; init; } = string.Empty;
    public Guid AlmacenId { get; init; }
    public string AlmacenCodigo { get; init; } = string.Empty;
    public string AlmacenNombre { get; init; } = string.Empty;
    public Guid DispositivoPosId { get; init; }
    public string DispositivoCodigo { get; init; } = string.Empty;
    public string DispositivoNombre { get; init; } = string.Empty;
    public int TipoMovimientoVenta { get; init; }
    public Guid ClienteConsumidorFinalId { get; init; }
    public string Serie { get; init; } = "A";
    public bool PermiteSobregiro { get; init; } = true;
    // Datos QR de pago (parametros POS_* por entidad; vacios si no estan configurados).
    public string TarjetaTransfermovil { get; init; } = string.Empty;
    public string TelefonoTransfermovil { get; init; } = string.Empty;
    public string ComercioEnzona { get; init; } = string.Empty;
    public string ConceptoQr { get; init; } = "Venta POS";
}

public sealed class DevolucionPosLineaRequest
{
    public Guid FacturaDetalleId { get; init; }
    public decimal Cantidad { get; init; }
}

public sealed class DevolucionPosRequest
{
    public Guid DispositivoPosId { get; init; }
    public Guid SesionCajaPosId { get; init; }
    public string Serie { get; init; } = "A";
    public string NumeroFactura { get; init; } = string.Empty;
    public string Motivo { get; init; } = string.Empty;
    public string FormaPagoReembolso { get; init; } = "EFECTIVO";
    public IReadOnlyList<DevolucionPosLineaRequest> Lineas { get; init; } = Array.Empty<DevolucionPosLineaRequest>();
}

public sealed class DevolucionPosResultDto
{
    public Guid DevolucionId { get; init; }
    public Guid FacturaId { get; init; }
    public string Serie { get; init; } = string.Empty;
    public string NumeroFactura { get; init; } = string.Empty;
    public decimal TotalDevuelto { get; init; }
    public string FormaPagoReembolso { get; init; } = string.Empty;
}

public sealed class FacturaPosLineaDto
{
    public Guid FacturaDetalleId { get; init; }
    public Guid ProductoId { get; init; }
    public string Producto { get; init; } = string.Empty;
    public decimal Cantidad { get; init; }
    public decimal CantidadDevuelta { get; init; }
    public decimal PrecioUnitario { get; init; }
    public decimal DescuentoPorcentaje { get; init; }
    public decimal ImpuestoPorcentaje { get; init; }
    public decimal SubtotalLinea { get; init; }
}

public sealed class FacturaPosDto
{
    public Guid FacturaId { get; init; }
    public string Serie { get; init; } = string.Empty;
    public string NumeroFactura { get; init; } = string.Empty;
    public DateTimeOffset Fecha { get; init; }
    public decimal Total { get; init; }
    public string Estado { get; init; } = string.Empty;
    public IReadOnlyList<FacturaPosLineaDto> Lineas { get; init; } = Array.Empty<FacturaPosLineaDto>();
}

public sealed class CrearUsuarioPosRequest
{
    public string NombreUsuario { get; init; } = string.Empty;
    public string NombreCompleto { get; init; } = string.Empty;
    public string? Email { get; init; }
    public string Password { get; init; } = string.Empty;
    public Guid SucursalId { get; init; }
    public IReadOnlyList<int> RolIds { get; init; } = Array.Empty<int>();
}

public sealed class ActualizarUsuarioPosRequest
{
    public string NombreCompleto { get; init; } = string.Empty;
    public string? Email { get; init; }
    public bool Activo { get; init; }
    public Guid? SucursalId { get; init; }
}

public sealed class AsignarRolesPosRequest
{
    public Guid SucursalId { get; init; }
    public IReadOnlyList<int> RolIds { get; init; } = Array.Empty<int>();
}

public sealed class CambiarPasswordPosRequest
{
    public string NewPassword { get; init; } = string.Empty;
}

public sealed class CrearRolPosRequest
{
    public string Codigo { get; init; } = string.Empty;
    public string Nombre { get; init; } = string.Empty;
    public string? Descripcion { get; init; }
    public IReadOnlyList<int> PermisoIds { get; init; } = Array.Empty<int>();
}

public sealed class ActualizarRolPosRequest
{
    public string Nombre { get; init; } = string.Empty;
    public string? Descripcion { get; init; }
}

public sealed class AsignarPermisosPosRequest
{
public IReadOnlyList<int> PermisoIds { get; init; } = Array.Empty<int>();
}

public sealed class PosCatalogoProductoDto
{
    public Guid serverId { get; init; }
    public string cod { get; init; } = string.Empty;
    public string nombre { get; init; } = string.Empty;
    public decimal precio { get; init; }
    public string origenPrecio { get; init; } = "SIN_PRECIO";
    public string unidad { get; init; } = string.Empty;
    public decimal existencias { get; init; }
}

/// <summary>
/// Petición de bloque de numeración para un terminal. El bloque se toma por encima de
/// lo ya facturado y de lo ya reservado, y adelanta el consecutivo de la entidad para
/// que el ERP no emita números dentro del bloque del POS.
/// </summary>
public sealed class SolicitarRangoNumeracionRequest
{
    public Guid DispositivoPosId { get; init; }
    public string? Serie { get; init; }
    public int? Cantidad { get; init; }
}

public sealed class PosRangoNumeracionDto
{
    public Guid Id { get; init; }
    public string Serie { get; init; } = string.Empty;
    public long NumeroDesde { get; init; }
    public long NumeroHasta { get; init; }
    public long SiguienteNumero { get; init; }
    public long Disponibles { get; init; }
    public bool Agotado { get; init; }
    public DateTimeOffset AsignadoEn { get; init; }
}

// ─── P0.4: alta de productos e inventario desde el terminal ──────────────────
// La idempotencia del alta usa el UUID local del terminal COMO Id del producto
// en el servidor: reenviar el mismo alta devuelve el producto ya creado sin
// duplicarlo, y el terminal solo tiene que guardar ese Id como serverId.

/// <summary>Alta de un producto creado en el terminal. Idempotente por <see cref="UuidLocal"/>.</summary>
public sealed class CrearProductoPosRequest
{
    public Guid UuidLocal { get; init; }
    public Guid? DispositivoPosId { get; init; }
    public string Codigo { get; init; } = string.Empty;
    public string? CodigoBarras { get; init; }
    public string Nombre { get; init; } = string.Empty;
    public string? Descripcion { get; init; }
    /// <summary>Id de unidad del servidor, si el terminal lo conoce.</summary>
    public int? UnidadMedidaId { get; init; }
    /// <summary>Clave de unidad del terminal (U, Kg, L, Pqt…); se mapea al catálogo del servidor.</summary>
    public string? UnidadMedida { get; init; }
    public decimal? Precio { get; init; }
    public string? Tipo { get; init; }
    public bool? Activo { get; init; }
}

public sealed class ProductoCreadoPosDto
{
    public Guid Id { get; init; }
    /// <summary>Alias de <see cref="Id"/>: el terminal guarda este valor como serverId.</summary>
    public Guid ServerId { get; init; }
    public Guid UuidLocal { get; init; }
    public string Codigo { get; init; } = string.Empty;
    public bool Duplicado { get; init; }
    /// <summary>True cuando el uuidLocal ya existía y el alta actualizó sus datos (edición remota).</summary>
    public bool Actualizado { get; init; }
}

/// <summary>
/// Movimiento de inventario registrado en el terminal (entrada, merma,
/// devolución a almacén o devolución de cliente). Idempotente por
/// (dispositivo, <see cref="UuidLocal"/>): el UUID local se usa como Id del
/// movimiento y como referencia externa (POS_INVENTARIO).
/// </summary>
public sealed class MovimientoInventarioPosRequest
{
    public Guid UuidLocal { get; init; }
    public Guid DispositivoPosId { get; init; }
    /// <summary>ENTRADA | MERMA | DEVOLUCION_ALMACEN | DEVOLUCION_CLIENTE | AJUSTE_INVENTARIO.</summary>
    public string Tipo { get; init; } = string.Empty;
    public Guid ProductoId { get; init; }
    public decimal Cantidad { get; init; }
    public Guid? AlmacenId { get; init; }
    public decimal? CostoUnitario { get; init; }
    public string? Nota { get; init; }
    public DateTimeOffset? Fecha { get; init; }
}

public sealed class MovimientoInventarioPosDto
{
    public Guid Id { get; init; }
    public Guid UuidLocal { get; init; }
    public string NumeroDocumento { get; init; } = string.Empty;
    public string Tipo { get; init; } = string.Empty;
    public bool Duplicado { get; init; }
}

// ─── P1.1: telemetría de sincronización reportada por el terminal ────────────

/// <summary>
/// Foto de la cola local del terminal que viaja en el heartbeat (opcional: un heartbeat
/// sin cuerpo sigue siendo válido). Se persiste como fila TELEMETRIA en pos_sync_log.
/// </summary>
public sealed class HeartbeatPosRequest
{
    public int? VentasPendientes { get; init; }
    public int? VentasConError { get; init; }
    public int? AntiguedadPendienteMasAntiguaMin { get; init; }
    public string? UltimoError { get; init; }
    public int? InventarioPendientes { get; init; }
    public int? InventarioConError { get; init; }
}

/// <summary>
/// Salud de sincronización de un dispositivo para el panel del ERP: lo que el servidor
/// tiene en cola (`pos_venta_pendiente`) y lo último que el terminal reportó por heartbeat.
/// </summary>
public sealed class SaludSyncDispositivoDto
{
    public Guid DispositivoPosId { get; init; }
    public string Codigo { get; init; } = string.Empty;
    public string Nombre { get; init; } = string.Empty;
    public string Estado { get; init; } = string.Empty;
    public DateTimeOffset? UltimaSincronizacion { get; init; }

    public int ServidorPendientes { get; init; }
    public int ServidorConError { get; init; }
    public int? ServidorAntiguedadMin { get; init; }
    public string? ServidorUltimoError { get; init; }

    public DateTimeOffset? TelemetriaEn { get; init; }
    public int? TerminalVentasPendientes { get; init; }
    public int? TerminalVentasConError { get; init; }
    public int? TerminalInventarioPendientes { get; init; }
    public int? TerminalInventarioConError { get; init; }
    public int? TerminalAntiguedadMin { get; init; }
    public string? TerminalUltimoError { get; init; }
}
