using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RapidoLog.Application.Common.Interfaces;

namespace RapidoLog.Infrastructure.Services;

public class AiRoutingService: IAiRoutingService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<AiRoutingService> _logger;

    public AiRoutingService(HttpClient httpClient, ILogger<AiRoutingService> logger) //Receives an HttpClient instance via Dependency Injection
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<StructuredAddress?> ExtractAddressAsync(string rawAddress)
    {
        var requestBody = new { rawAddress = rawAddress};
        var writeOptions = new JsonSerializerOptions { PropertyNamingPolicy = null}; // ensure the request body is sent exactly as it is
        var readOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive=true}; //(from the Python/LLM API) into standard C# property names.

        // Never log the address itself: it is personal data.
        try
        {
            var response = await _httpClient.PostAsJsonAsync("api/extract-address", requestBody, writeOptions);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<StructuredAddress>(readOptions);

            if (result is not null
                && !string.IsNullOrWhiteSpace(result.Street) && !string.IsNullOrWhiteSpace(result.Postcode)
                && !string.IsNullOrWhiteSpace(result.City) && !string.IsNullOrWhiteSpace(result.State))
                return result;

            _logger.LogWarning("Address parser returned an incomplete address.");
        }
        // TaskCanceledException is how HttpClient reports its timeout.
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning("Address parser failed: {Error}", ex.GetType().Name);
        }

        return null;
    }
}
