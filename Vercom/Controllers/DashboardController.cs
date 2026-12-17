using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using VERCOM.Security;
using VERCOM.Services;

namespace VERCOM.Controllers;

[Authorize]
public class DashboardController : Controller
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly IIntelligenceService _intelligenceService;
    private readonly IAdminService _adminService;
    private readonly IEntidadProvider _entidadProvider;
    private readonly IExchangeRateService _exchangeRateService;
    private readonly IMemoryCache _cache;

    public DashboardController(IIntelligenceService intelligenceService, IAdminService adminService, IEntidadProvider entidadProvider, IExchangeRateService exchangeRateService, IMemoryCache cache)
    {
        _intelligenceService = intelligenceService;
        _adminService = adminService;
        _entidadProvider = entidadProvider;
        _exchangeRateService = exchangeRateService;
        _cache = cache;
    }

    public async Task<IActionResult> Index(string rango = "mes")
    {
        if (_entidadProvider.IsMaster)
        {
            var masterVm = await _cache.GetOrCreateAsync("dashboard:master", entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheTtl;
                return _adminService.GetMasterDashboardStatsAsync();
            });
            var tasaCambio = await _exchangeRateService.GetCubaFloatingRatesAsync();
            if (masterVm is not null)
            {
                masterVm.TasaCambio = tasaCambio;
            }
            return View("Master", masterVm);
        }

        var rangoNorm = (rango ?? "mes").Trim().ToLowerInvariant();
        if (rangoNorm != "hoy" && rangoNorm != "7d" && rangoNorm != "30d"
            && rangoNorm != "mes" && rangoNorm != "trimestre")
        {
            rangoNorm = "mes";
        }

        var entidadId = _entidadProvider.CurrentEntidadId;
        var cacheKey = $"dashboard:entidad:{entidadId}:{rangoNorm}";
        var vm = await _cache.GetOrCreateAsync(cacheKey, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            return _intelligenceService.GetDashboardContextAsync(entidadId, rangoNorm);
        });
        var tasaCambioEntidad = await _exchangeRateService.GetCubaFloatingRatesAsync();
        if (vm is not null)
        {
            vm.TasaCambio = tasaCambioEntidad;
        }
        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> PosPartial()
    {
        if (_entidadProvider.IsMaster)
        {
            return PartialView("_PosCard", new VERCOM.ViewModels.DashboardViewModel());
        }

        var entidadId = _entidadProvider.CurrentEntidadId;
        var vm = await _intelligenceService.GetPosContextAsync(entidadId);
        return PartialView("_PosCard", vm);
    }
}
