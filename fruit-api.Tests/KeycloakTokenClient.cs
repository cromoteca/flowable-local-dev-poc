using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FruitApi.Tests;

/// <summary>
/// Fetches Keycloak access tokens via the resource owner password grant.
/// Requires Keycloak to be running (--profile auth stack).
/// </summary>
public static class KeycloakTokenClient
{
    private static readonly HttpClient Http = new();

    public static async Task<string> GetAccessTokenAsync(
        string username,
        string password,
        string clientId = "angular-app")
    {
        var url = $"{TestSettings.KeycloakUrl}/realms/juice-bar/protocol/openid-connect/token";
        var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"]  = clientId,
            ["username"]   = username,
            ["password"]   = password,
        });

        var response = await Http.PostAsync(url, content);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"Keycloak token request failed for '{username}' ({(int)response.StatusCode}): {body}");
        }

        var result = await response.Content.ReadFromJsonAsync<JsonObject>();
        return result!["access_token"]!.GetValue<string>();
    }
}
