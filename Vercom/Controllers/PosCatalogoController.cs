using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using VERCOM.DTOs;
using VERCOM.Services;

namespace VERCOM.Controllers;

[ApiController]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
[Route("api/pos/catalogo")]
[EnableRateLimiting("pos-api")]
public sealed class PosCatalogoController : ControllerBase
{
    private readonly PosCatalogoService _service;
    private readonly PosInventarioService _inventarioService;

    public PosCatalogoController(PosCatalogoService service, PosInventarioService inventarioService)
    {
        _service = service;
        _inventarioService = inventarioService;
    }

    [HttpGet("productos")]
    public async Task<ActionResult<IReadOnlyList<PosProductoDto>>> GetProductos(
        [FromQuery] Guid almacenId,
        [FromQuery] Guid? familiaId = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTimeOffset? updatedSince = null,
        CancellationToken cancellationToken = default)
    {
        if (almacenId == Guid.Empty) return BadRequest("almacenId es obligatorio.");
        var entidadIdRaw = User.FindFirstValue("EntidadId");
        if (!Guid.TryParse(entidadIdRaw, out var entidadId) || entidadId == Guid.Empty) return Unauthorized();
        return Ok(await _service.GetProductosAsync(almacenId, entidadId, familiaId, search, updatedSince, cancellationToken));
    }

    // P0.4: alta de productos creados en el terminal. Idempotente por uuidLocal
    // (el servidor lo usa como Id); un código duplicado con otro uuid es 409.
    [HttpPost("productos")]
    public async Task<ActionResult> CrearProducto([FromBody] CrearProductoPosRequest request, CancellationToken cancellationToken = default)
    {
        var entidadIdRaw = User.FindFirstValue("EntidadId");
        if (!Guid.TryParse(entidadIdRaw, out var entidadId) || entidadId == Guid.Empty) return Unauthorized();
        var result = await _inventarioService.CrearProductoAsync(entidadId, request, cancellationToken);
        if (result.Error is not null)
            return result.Conflict ? Conflict(new { message = result.Error }) : BadRequest(new { message = result.Error });
        return result.Duplicado ? Ok(result.Result) : StatusCode(StatusCodes.Status201Created, result.Result);
    }

    [HttpGet("familias")]
    public async Task<ActionResult<IReadOnlyList<object>>> GetFamilias(CancellationToken cancellationToken = default)
    {
        var entidadIdRaw = User.FindFirstValue("EntidadId");
        if (!Guid.TryParse(entidadIdRaw, out var entidadId) || entidadId == Guid.Empty) return Unauthorized();
        return Ok(await _service.GetFamiliasAsync(entidadId, cancellationToken));
    }

    [HttpGet("precios")]
    public async Task<ActionResult> GetPrecios([FromQuery] Guid? clienteId, CancellationToken cancellationToken = default)
    {
        var entidadIdRaw = User.FindFirstValue("EntidadId");
        if (!Guid.TryParse(entidadIdRaw, out var entidadId) || entidadId == Guid.Empty) return Unauthorized();
        return Ok(await _service.GetPreciosAsync(entidadId, clienteId, cancellationToken));
    }

    [HttpGet("clientes")]
    public async Task<ActionResult> GetClientes(CancellationToken cancellationToken = default)
    {
        var entidadIdRaw = User.FindFirstValue("EntidadId");
        if (!Guid.TryParse(entidadIdRaw, out var entidadId) || entidadId == Guid.Empty) return Unauthorized();
        return Ok(await _service.GetClientesAsync(entidadId, cancellationToken));
    }

    [HttpGet("dispositivos")]
    public async Task<ActionResult<IReadOnlyList<PosDispositivoDto>>> GetDispositivos(CancellationToken cancellationToken = default)
    {
        var entidadIdRaw = User.FindFirstValue("EntidadId");
        if (!Guid.TryParse(entidadIdRaw, out var entidadId) || entidadId == Guid.Empty) return Unauthorized();
        return Ok(await _service.GetDispositivosAsync(entidadId, cancellationToken));
    }
}