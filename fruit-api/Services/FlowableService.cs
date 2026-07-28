using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace FruitApi.Services;

public class FlowableOptions
{
    public string BaseUrl { get; set; } = "http://flowable-work:8080";
    public string KeycloakTokenUrl { get; set; } = "";
    public string ClientId { get; set; } = "fruit-api";
    public string ClientSecret { get; set; } = "";
}

/// <summary>
/// Fetches and caches a Keycloak Bearer token for the fruit-api service account
/// via the client_credentials grant. Thread-safe.
/// </summary>
public class FlowableTokenProvider(IOptions<FlowableOptions> opts)
{
    private readonly FlowableOptions _opts = opts.Value;
    private readonly HttpClient _http = new();
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;
    private DateTime _expiry = DateTime.MinValue;

    public async Task<string> GetTokenAsync()
    {
        if (_token is not null && DateTime.UtcNow < _expiry)
            return _token;

        await _lock.WaitAsync();
        try
        {
            if (_token is not null && DateTime.UtcNow < _expiry)
                return _token;

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _opts.ClientId,
                ["client_secret"] = _opts.ClientSecret
            });

            var resp = await _http.PostAsync(_opts.KeycloakTokenUrl, form);
            resp.EnsureSuccessStatusCode();
            var result = await resp.Content.ReadFromJsonAsync<JsonObject>();
            _token = result!["access_token"]!.GetValue<string>();
            var expiresIn = result["expires_in"]?.GetValue<int>() ?? 300;
            _expiry = DateTime.UtcNow.AddSeconds(expiresIn - 30);
            return _token;
        }
        finally
        {
            _lock.Release();
        }
    }
}

/// <summary>
/// DelegatingHandler that injects a Keycloak Bearer token into every outbound
/// Flowable REST request.
/// </summary>
public class BearerTokenHandler(FlowableTokenProvider tokenProvider) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = await tokenProvider.GetTokenAsync();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}

public class FlowableService(HttpClient http)
{
    // API prefixes per Flowable Work enterprise URL structure
    private const string Cmmn     = "/cmmn-api";
    private const string Process  = "/process-api";

    public async Task<string> StartCaseAsync(
        string caseDefinitionKey, int orderId, string customerName, string customerEmail)
    {
        var body = new
        {
            caseDefinitionKey,
            businessKey = $"order-{orderId}",
            variables = new object[]
            {
                new { name = "orderId",       type = "integer", value = orderId },
                new { name = "customerName",  type = "string",  value = customerName },
                new { name = "customerEmail", type = "string",  value = customerEmail }
            }
        };

        var response = await http.PostAsync($"{Cmmn}/cmmn-runtime/case-instances", JsonContent.Create(body));
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<JsonObject>();
        return result!["id"]!.GetValue<string>();
    }

    public async Task<string?> FindPlanItemInstanceIdAsync(string caseInstanceId, string planItemDefinitionId)
    {
        var url = $"{Cmmn}/cmmn-runtime/plan-item-instances?caseInstanceId={Uri.EscapeDataString(caseInstanceId)}&planItemDefinitionId={planItemDefinitionId}";
        var response = await http.GetAsync(url);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<JsonObject>();
        var data = result?["data"]?.AsArray();
        if (data is null or { Count: 0 }) return null;

        foreach (var item in data)
        {
            var state = item?["state"]?.GetValue<string>();
            if (state == "available") return item!["id"]!.GetValue<string>();
        }
        return null;
    }

    public async Task TriggerPlanItemAsync(string planItemInstanceId, Dictionary<string, object>? variables = null)
    {
        object bodyObj = variables is { Count: > 0 }
            ? new
            {
                action = "trigger",
                variables = variables.Select(kv => new { name = kv.Key, value = kv.Value }).ToArray()
            }
            : new { action = "trigger" };

        var response = await http.PutAsync($"{Cmmn}/cmmn-runtime/plan-item-instances/{planItemInstanceId}", JsonContent.Create(bodyObj));
        response.EnsureSuccessStatusCode();
    }

    public async Task<string?> FindTaskIdAsync(string caseInstanceId, string taskDefinitionKey, bool includeChildren = false)
    {
        var param = includeChildren ? "caseInstanceIdWithChildren" : "caseInstanceId";
        var url = $"{Process}/runtime/tasks?{param}={Uri.EscapeDataString(caseInstanceId)}&taskDefinitionKey={taskDefinitionKey}";
        var response = await http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonObject>();
        var data = result?["data"]?.AsArray();
        return data is { Count: > 0 } ? data[0]!["id"]!.GetValue<string>() : null;
    }

    public async Task CompleteTaskAsync(string taskId, Dictionary<string, object>? variables = null, bool isCmmn = false)
    {
        var baseUrl = isCmmn
            ? $"{Cmmn}/cmmn-runtime/tasks"
            : $"{Process}/runtime/tasks";

        var claimResponse = await http.PostAsync($"{baseUrl}/{taskId}", JsonContent.Create(new { action = "claim", assignee = "admin" }));
        if (!claimResponse.IsSuccessStatusCode && claimResponse.StatusCode != System.Net.HttpStatusCode.Conflict)
        {
            var claimError = await claimResponse.Content.ReadAsStringAsync();
            throw new HttpRequestException($"Claim task {taskId} failed {(int)claimResponse.StatusCode}: {claimError}");
        }

        var body = new
        {
            action = "complete",
            variables = variables?
                .Select(kv => new { name = kv.Key, value = kv.Value, type = InferType(kv.Value) })
                .ToArray()
                ?? Array.Empty<object>()
        };
        var response = await http.PostAsync($"{baseUrl}/{taskId}", JsonContent.Create(body));
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"Complete task {taskId} failed {(int)response.StatusCode}: {errorBody}");
        }
    }

    private static string InferType(object value) => value switch
    {
        int or long => "integer",
        bool        => "boolean",
        double      => "double",
        _           => "string"
    };

    public async Task SetCaseVariablesAsync(string caseInstanceId, Dictionary<string, object> variables)
    {
        var body = variables
            .Select(kv => new { name = kv.Key, value = kv.Value, type = InferType(kv.Value) })
            .ToArray();
        var response = await http.PutAsync($"{Cmmn}/cmmn-runtime/case-instances/{caseInstanceId}/variables", JsonContent.Create(body));
        response.EnsureSuccessStatusCode();
    }

    public async Task TerminateCaseAsync(string caseInstanceId)
    {
        var response = await http.DeleteAsync($"{Cmmn}/cmmn-runtime/case-instances/{caseInstanceId}");
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
            response.EnsureSuccessStatusCode();
    }

    public async Task<HashSet<string>> GetReachedMilestoneNamesAsync(string caseInstanceId)
    {
        var url = $"{Cmmn}/cmmn-history/historic-milestone-instances?caseInstanceId={Uri.EscapeDataString(caseInstanceId)}&size=50";
        var response = await http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonObject>();
        var data = result?["data"]?.AsArray() ?? [];
        return data
            .Select(item => item?["name"]?.GetValue<string>())
            .Where(name => name != null)
            .Select(name => name!)
            .ToHashSet();
    }

    public async Task<List<(string? FulfilledBy, DateTime? FulfilledAt)>> GetRefillFulfilmentsAsync(string caseInstanceId)
    {
        var planUrl = $"{Cmmn}/cmmn-history/historic-planitem-instances" +
                      $"?caseInstanceId={Uri.EscapeDataString(caseInstanceId)}" +
                      $"&planItemDefinitionId=processTask_handleRefill" +
                      $"&planItemInstanceState=completed&size=100";
        var planResp = await http.GetAsync(planUrl);
        if (!planResp.IsSuccessStatusCode) return [];
        var planData = (await planResp.Content.ReadFromJsonAsync<JsonObject>())?["data"]?.AsArray() ?? [];

        var list = new List<(string? FulfilledBy, DateTime? FulfilledAt)>();
        foreach (var planItem in planData)
        {
            var procInstId = NodeToString(planItem?["referenceId"]);
            if (procInstId is null) continue;

            var taskUrl = $"{Process}/history/historic-task-instances" +
                          $"?processInstanceId={Uri.EscapeDataString(procInstId)}" +
                          $"&taskDefinitionKey=humanTask_provideIngredient&finished=true&size=10";
            var taskResp = await http.GetAsync(taskUrl);
            if (!taskResp.IsSuccessStatusCode) continue;
            var taskData = (await taskResp.Content.ReadFromJsonAsync<JsonObject>())?["data"]?.AsArray() ?? [];
            if (taskData.Count == 0) continue;

            var task = taskData[0]!;
            var assignee = NodeToString(task["assignee"]);
            var endTimeStr = NodeToString(task["endTime"]);
            DateTime? endTime = endTimeStr is not null &&
                DateTimeOffset.TryParse(endTimeStr, out var dto) ? dto.UtcDateTime : null;
            list.Add((assignee, endTime));
        }

        return [.. list.OrderBy(f => f.FulfilledAt ?? DateTime.MaxValue)];
    }

    private static string? NodeToString(JsonNode? node) => node switch
    {
        null => null,
        System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.GetValue<object>().ToString()
    };

    public async Task<Dictionary<string, string?>> GetCaseVariablesAsync(string caseInstanceId)
    {
        var url = $"{Cmmn}/cmmn-runtime/case-instances/{caseInstanceId}/variables";
        var response = await http.GetAsync(url);
        if (!response.IsSuccessStatusCode) return [];
        var data = await response.Content.ReadFromJsonAsync<JsonArray>() ?? [];
        return data
            .Where(v => v != null)
            .ToDictionary(
                v => v!["name"]!.GetValue<string>(),
                v => NodeToString(v!["value"]));
    }
}
