using System.Net;
using System.Text.Json;
using WoWForeverAh.Models;

namespace WoWForeverAh.Services;

/// <summary>
/// Thin HTTP client for the Umbral Market API (https://umbralmarket.com/forever/developers).
/// All endpoints are GET, return JSON, prices in copper, timestamps in unix seconds.
/// Retries transient failures (timeout, 429, 5xx) a couple of times.
/// </summary>
public sealed class UmbralClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private const int MaxAttempts = 3;

    private readonly HttpClient _http;
    private readonly ILogger<UmbralClient> _log;

    public UmbralClient(HttpClient http, ILogger<UmbralClient> log)
    {
        _http = http;
        _log = log;
    }

    public Task<UmbralHousesResponse> GetHousesAsync(string region, CancellationToken ct) =>
        GetJsonAsync<UmbralHousesResponse>($"houses?region={region}", ct);

    public Task<UmbralItemsResponse> GetItemsAsync(string region, int house, CancellationToken ct) =>
        GetJsonAsync<UmbralItemsResponse>($"items?region={region}&house={house}", ct);

    public Task<UmbralHistoryResponse> GetHistoryAsync(int itemId, string region, int house, string period, CancellationToken ct) =>
        GetJsonAsync<UmbralHistoryResponse>($"history/{itemId}?region={region}&house={house}&period={period}", ct);

    public Task<UmbralSearchResponse> SearchAsync(string query, CancellationToken ct) =>
        GetJsonAsync<UmbralSearchResponse>($"search?q={Uri.EscapeDataString(query)}", ct);

    /// <summary>Single item info (used as a name/icon fallback when adding to the watchlist).</summary>
    public Task<UmbralItemResponse> GetItemAsync(int itemId, string region, CancellationToken ct) =>
        GetJsonAsync<UmbralItemResponse>($"item/{itemId}?region={region}", ct);

    private async Task<T> GetJsonAsync<T>(string path, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await _http.GetAsync(path, ct);
                if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                    throw new HttpRequestException($"Umbral returned HTTP {(int)response.StatusCode} for {path}.");
                response.EnsureSuccessStatusCode();

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                var value = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct);
                return value ?? throw new InvalidOperationException($"Umbral returned no body for {path}.");
            }
            catch (Exception ex) when (attempt < MaxAttempts && !ct.IsCancellationRequested
                                       && ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                var delay = TimeSpan.FromSeconds(2L * attempt);
                _log.LogWarning(ex, "Umbral request {Path} failed (attempt {Attempt}/{Max}); retrying in {Seconds}s",
                    path, attempt, MaxAttempts, delay.TotalSeconds);
                await Task.Delay(delay, ct);
            }
        }
    }
}