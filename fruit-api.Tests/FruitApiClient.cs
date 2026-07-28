using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FruitApi.Models;

namespace FruitApi.Tests;

/// <summary>
/// Typed HTTP client for the fruit-api under test.
/// Requires a Keycloak Bearer token — use the static factory methods to create an
/// instance authenticated as a specific user.
/// </summary>
public class FruitApiClient
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true,
    };

    public FruitApiClient(string bearerToken)
    {
        _http = new HttpClient { BaseAddress = new Uri(TestSettings.FruitApiUrl) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
    }

    public static async Task<FruitApiClient> ForCustomerAsync(
        string username = null!, string password = null!)
    {
        username ??= TestSettings.CustomerUsername;
        password ??= TestSettings.CustomerPassword;
        return new(await KeycloakTokenClient.GetAccessTokenAsync(username, password));
    }

    public static async Task<FruitApiClient> ForBaristaAsync(
        string username = null!, string password = null!)
    {
        username ??= TestSettings.BaristaUsername;
        password ??= TestSettings.BaristaPassword;
        return new(await KeycloakTokenClient.GetAccessTokenAsync(username, password));
    }

    public static async Task<FruitApiClient> ForManagerAsync()
        => new(await KeycloakTokenClient.GetAccessTokenAsync(
            TestSettings.ManagerUsername, TestSettings.ManagerPassword));

    private async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<T>(JsonOpts))!;
        if (response.Headers.TryGetValues("X-Flowable-Error", out var errors))
            throw new InvalidOperationException($"Flowable error: {string.Join("; ", errors)}");
        return result;
    }

    // ── Customer endpoints ───────────────────────────────────────────────────

    public async Task<Order> PlaceOrderAsync(
        string customerName, string customerEmail,
        params (int recipeId, int qty)[] items)
    {
        var body = new
        {
            customerName,
            customerEmail,
            items = items.Select(i => new { recipeId = i.recipeId, quantity = i.qty }).ToArray()
        };
        var response = await _http.PostAsJsonAsync("/api/orders", body);
        return await ReadAsync<Order>(response);
    }

    public async Task<Order> CompleteOrderAsync(int orderId)
    {
        var response = await _http.PostAsync($"/api/orders/{orderId}/complete", null);
        return await ReadAsync<Order>(response);
    }

    public async Task<Order> GetOrderAsync(int orderId)
    {
        var response = await _http.GetAsync($"/api/orders/{orderId}");
        return await ReadAsync<Order>(response);
    }

    public async Task<List<Order>> ListOrdersAsync()
    {
        var response = await _http.GetAsync("/api/orders");
        return await ReadAsync<List<Order>>(response);
    }

    // ── Barista endpoints ────────────────────────────────────────────────────

    public async Task<RefillRequest> RequestRefillAsync(int orderId, int fruitId)
    {
        var response = await _http.PostAsync(
            $"/api/orders/{orderId}/refill-requests?fruitId={fruitId}", null);
        return await ReadAsync<RefillRequest>(response);
    }

    // ── Manager / stock endpoints ────────────────────────────────────────────

    public async Task SetStockAsync(int fruitId, int quantity)
    {
        var response = await _http.PutAsJsonAsync($"/api/stock/{fruitId}", new { quantity });
        response.EnsureSuccessStatusCode();
    }

    public async Task<List<FruitApi.Models.FruitStock>> GetStockAsync()
    {
        var response = await _http.GetAsync("/api/stock");
        return await ReadAsync<List<FruitApi.Models.FruitStock>>(response);
    }
}
