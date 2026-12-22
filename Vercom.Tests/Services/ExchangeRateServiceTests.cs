using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using VERCOM.Services;

namespace Vercom.Tests.Services;

public sealed class ExchangeRateServiceTests
{
    [Fact]
    public async Task GetCubaFloatingRatesAsync_ParsesUsdAndEur()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var factory = CreateFactory(HttpStatusCode.OK,
            """
            {"tasas":[
              {"codigoMoneda":"EUR","tasaEspecial":989.4798,"tasaOficial":25.6176,"tasaPublica":128.088,"fechaDia":"2026-12-17T00:00:00.000Z"},
              {"codigoMoneda":"USD","tasaEspecial":927,"tasaOficial":24,"tasaPublica":120,"fechaDia":"2026-12-17T00:00:00.000Z"}
            ]}
            """);

        var service = new ExchangeRateService(factory.Object, cache, Mock.Of<ILogger<ExchangeRateService>>());

        var result = await service.GetCubaFloatingRatesAsync();

        Assert.True(result.IsAvailable);
        Assert.Equal(927m, result.UsdCup);
        Assert.Equal(989.4798m, result.EurCup);
        Assert.Equal(24m, result.OfficialUsdCup);
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero), result.EffectiveDate);
    }

    [Fact]
    public async Task GetCubaFloatingRatesAsync_ReturnsUnavailableOnApiError()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var factory = CreateFactory(HttpStatusCode.ServiceUnavailable, "");

        var service = new ExchangeRateService(factory.Object, cache, Mock.Of<ILogger<ExchangeRateService>>());

        var result = await service.GetCubaFloatingRatesAsync();

        Assert.False(result.IsAvailable);
    }

    private static Mock<IHttpClientFactory> CreateFactory(HttpStatusCode statusCode, string content)
    {
        var handler = new StubHttpMessageHandler(statusCode, content);
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.bc.gob.cu/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("BccExchangeRates")).Returns(client);
        return factory;
    }

    private sealed class StubHttpMessageHandler(HttpStatusCode statusCode, string content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
        }
    }
}
