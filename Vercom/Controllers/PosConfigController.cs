using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using VERCOM.DTOs;
using VERCOM.Services;

namespace VERCOM.Controllers;

[ApiController]
[Route("api/pos/config")]
[EnableRateLimiting("pos-api")]
public sealed class PosConfigController : ControllerBase
{
    private readonly PosConfigService _service;

    public PosConfigController(PosConfigService service) => _service = service;

    /// <summary>
    /// Auto-configuración de terminal POS: dado el identificador de hardware (MAC WiFi) registrado,
    /// devuelve entidad, sucursal, almacén, dispositivo, tipo de movimiento de venta y cliente mostrador.
    /// </summary>
    [AllowAnonymous]
    [EnableRateLimiting("pos-config")]
    [HttpPost("dispositivo")]
    public async Task<ActionResult<DispositivoConfigDto>> GetConfiguracion([FromBody] DispositivoConfigRequest request, CancellationToken cancellationToken = default)
    {
        var config = await _service.GetConfiguracionAsync(request.IdentificadorHardware, cancellationToken);
        return config is null
            ? NotFound(new { message = "El dispositivo POS no está registrado en el sistema o se encuentra inactivo." })
            : Ok(config);
    }

    /// <summary>
    /// Configuración para el terminal web del ERP: mismo contenido que la auto-configuración por
    /// hardware, pero el dispositivo se elige por id (el navegador no tiene MAC registrada).
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpGet("terminal")]
    public async Task<ActionResult<DispositivoConfigDto>> GetTerminal([FromQuery] Guid dispositivoPosId, CancellationToken cancellationToken = default)
    {
        if (dispositivoPosId == Guid.Empty) return BadRequest(new { message = "dispositivoPosId es obligatorio." });

        Guid? entidadId = null;
        if (!User.IsInRole("MASTER") && Guid.TryParse(User.FindFirstValue("EntidadId"), out var entidad) && entidad != Guid.Empty)
            entidadId = entidad;

        var config = await _service.GetConfiguracionPorDispositivoAsync(dispositivoPosId, entidadId, cancellationToken);
        return config is null
            ? NotFound(new { message = "El dispositivo POS no existe, está inactivo o no pertenece a su entidad." })
            : Ok(config);
    }

    /// <summary>
    /// QR de pago para el terminal web: mismo texto que genera el Android
    /// (`QrPaymentHelper`) con los datos de los parametros POS_* de la entidad del
    /// dispositivo, renderizado a PNG aqui mismo (el navegador no trae libreria QR).
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpGet("qr")]
    public async Task<ActionResult> GetQr(
        [FromQuery] Guid dispositivoPosId,
        [FromQuery] string tipo,
        [FromQuery] decimal monto,
        CancellationToken cancellationToken = default)
    {
        if (dispositivoPosId == Guid.Empty) return BadRequest(new { message = "dispositivoPosId es obligatorio." });
        var tipoNormalizado = (tipo ?? string.Empty).Trim().ToUpperInvariant();
        if (tipoNormalizado is not ("TRANSFERMOVIL" or "ENZONA"))
            return BadRequest(new { message = "Tipo de QR no soportado: use TRANSFERMOVIL o ENZONA." });
        if (monto <= 0) return BadRequest(new { message = "El monto del QR debe ser mayor que cero." });

        Guid? entidadId = null;
        if (!User.IsInRole("MASTER") && Guid.TryParse(User.FindFirstValue("EntidadId"), out var entidad) && entidad != Guid.Empty)
            entidadId = entidad;

        var config = await _service.GetConfiguracionPorDispositivoAsync(dispositivoPosId, entidadId, cancellationToken);
        if (config is null)
            return NotFound(new { message = "El dispositivo POS no existe, está inactivo o no pertenece a su entidad." });

        string texto;
        if (tipoNormalizado == "TRANSFERMOVIL")
        {
            if (string.IsNullOrWhiteSpace(config.TarjetaTransfermovil))
                return BadRequest(new { message = "La tarjeta de Transfermóvil no está configurada (parámetro POS_TARJETA_TRANSFERMOVIL)." });
            texto = PosQrHelper.Transfermovil(config.TarjetaTransfermovil, config.TelefonoTransfermovil);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(config.ComercioEnzona))
                return BadRequest(new { message = "El comercio de Enzona no está configurado (parámetro POS_COMERCIO_ENZONA)." });
            texto = PosQrHelper.Enzona(config.ComercioEnzona, monto, config.ConceptoQr);
        }

        var png = PosQrHelper.Png(texto);
        return Ok(new
        {
            tipo = tipoNormalizado,
            texto,
            monto,
            imagenPng = "data:image/png;base64," + Convert.ToBase64String(png)
        });
    }
}