using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using VERCOM.DTOs;
using VERCOM.Services;

namespace VERCOM.Controllers;

// P0.4: movimientos de inventario registrados en el terminal (entradas, mermas,
// devoluciones). Idempotentes por (dispositivo, uuidLocal); se aplican a la
// existencia del servidor con Canal = POS.
[ApiController]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
[Route("api/pos/inventario")]
[EnableRateLimiting("pos-api")]
public sealed class PosInventarioController : ControllerBase
{
    private readonly PosInventarioService _service;

    public PosInventarioController(PosInventarioService service) => _service = service;

    [HttpPost("movimientos")]
    public async Task<ActionResult> RegistrarMovimiento([FromBody] MovimientoInventarioPosRequest request, CancellationToken cancellationToken = default)
    {
        var entidadIdRaw = User.FindFirstValue("EntidadId");
        if (!Guid.TryParse(entidadIdRaw, out var entidadId) || entidadId == Guid.Empty) return Unauthorized();
        var result = await _service.RegistrarMovimientoAsync(entidadId, request, cancellationToken);
        if (result.Error is not null)
            return result.Conflict ? Conflict(new { message = result.Error }) : BadRequest(new { message = result.Error });
        return result.Duplicado ? Ok(result.Result) : StatusCode(StatusCodes.Status201Created, result.Result);
    }
}
