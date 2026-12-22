using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace VERCOM.Services;

public interface IExchangeRateService
{
    Task<ExchangeRateResult> GetCubaFloatingRatesAsync(CancellationToken cancellationToken = default);
}

public sealed record ExchangeRateResult
{
    public decimal? UsdCup { get; init; }
    public decimal? EurCup { get; init; }
    public decimal? OfficialUsdCup { get; init; }
    public DateTimeOffset? EffectiveDate { get; init; }
    public bool IsAvailable { get; init; }
    public string SourceUrl { get; init; } = "https://api.bc.gob.cu/v1/tasas-de-cambio/activas";
}

public sealed class ExchangeRateService : IExchangeRateService
{
    private const string CacheKey = "bcc:floating-rates:segment-iii";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(15);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ExchangeRateService> _logger;

    public ExchangeRateService(IHttpClientFactory httpClientFactory, IMemoryCache cache, ILogger<ExchangeRateService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _logger = logger;
    }

    public async Task<ExchangeRateResult> GetCubaFloatingRatesAsync(CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(CacheKey, out ExchangeRateResult? cached) && cached is not null)
            return cached;

        try
        {
            var client = _httpClientFactory.CreateClient("BccExchangeRates");
            using var response = await client.GetAsync("v1/tasas-de-cambio/activas", cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!document.RootElement.TryGetProperty("tasas", out var tasas)
                || tasas.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("La API del BCC no devolvió la colección 'tasas'.");
            }

            decimal? usd = null;
            decimal? eur = null;
            decimal? officialUsd = null;
            DateTimeOffset? effectiveDate = null;

            foreach (var tasa in tasas.EnumerateArray())
            {
                var code = tasa.TryGetProperty("codigoMoneda", out var codeElement)
                    ? codeElement.GetString()
                    : null;

                DateTimeOffset? GetDate(string propertyName)
                {
                    if (!tasa.TryGetProperty(propertyName, out var dateElement)
                        || dateElement.ValueKind != JsonValueKind.String
                        || !DateTimeOffset.TryParse(dateElement.GetString(), out var date))
                        return null;

                    return date;
                }

                decimal? GetDecimal(string propertyName)
                {
                    if (!tasa.TryGetProperty(propertyName, out var valueElement))
                        return null;
                    return valueElement.ValueKind == JsonValueKind.Number
                        && valueElement.TryGetDecimal(out var value)
                        ? value
                        : null;
                }

                effectiveDate ??= GetDate("fechaDia") ?? GetDate("fechaDesde");

                if (string.Equals(code, "USD", StringComparison.OrdinalIgnoreCase))
                {
                    usd = GetDecimal("tasaEspecial");
                    officialUsd = GetDecimal("tasaOficial");
                }
                else if (string.Equals(code, "EUR", StringComparison.OrdinalIgnoreCase))
                {
                    eur = GetDecimal("tasaEspecial");
                }
            }

            if (usd is null)
                throw new InvalidDataException("La API del BCC no devolvió la tasa especial USD del segmento III.");

            var result = new ExchangeRateResult
            {
                UsdCup = usd,
                EurCup = eur,
                OfficialUsdCup = officialUsd,
                EffectiveDate = effectiveDate,
                IsAvailable = true
            };

            _cache.Set(CacheKey, result, CacheDuration);
            return result;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
        {
            _logger.LogWarning(ex, "No fue posible obtener las tasas flotantes del Banco Central de Cuba");
            return new ExchangeRateResult { IsAvailable = false };
        }
    }
}
