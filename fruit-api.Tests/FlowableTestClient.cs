using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Net.Http.Json;

namespace FruitApi.Tests;

/// <summary>
/// Direct Flowable REST client used in tests for state assertions and teardown.
/// Not a replacement for the fruit-api — only used to observe and clean up Flowable state.
/// </summary>
public class FlowableTestClient
{
    private readonly HttpClient _http;
    private readonly string _username;

    // API prefixes per Flowable Work enterprise URL structure
    private const string Cmmn     = "/cmmn-api";
    private const string Process  = "/process-api";
    private const string Platform = "/platform-api";

    public FlowableTestClient(string bearerToken, string username)
    {
        _http = new HttpClient { BaseAddress = new Uri(TestSettings.FlowableUrl) };
        _http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", bearerToken);
        _username = username;
    }

    public static async Task<FlowableTestClient> ForAdminAsync()
    {
        var token = await KeycloakTokenClient.GetAccessTokenAsync(
            TestSettings.FlowableUsername, TestSettings.FlowablePassword);
        return new FlowableTestClient(token, TestSettings.FlowableUsername);
    }

    /// <summary>
    /// Authenticates as a real, non-admin user via the same password grant + client the
    /// Angular app uses. Use this (not <see cref="ForAdminAsync"/>) whenever a test wants to
    /// exercise Flowable's actual candidate-group / case-involvement authorization checks,
    /// since admin tokens bypass them entirely.
    /// </summary>
    public static async Task<FlowableTestClient> ForUserAsync(string username, string password)
    {
        var token = await KeycloakTokenClient.GetAccessTokenAsync(username, password);
        return new FlowableTestClient(token, username);
    }

    /// <summary>Polls until the predicate returns non-null or the timeout elapses.</summary>
    public static async Task<T> PollAsync<T>(
        Func<Task<T?>> probe,
        TimeSpan? timeout = null,
        TimeSpan? interval = null) where T : class
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        var delay = interval ?? TimeSpan.FromMilliseconds(500);
        while (DateTime.UtcNow < deadline)
        {
            var result = await probe();
            if (result is not null) return result;
            await Task.Delay(delay);
        }
        throw new TimeoutException($"Condition not met within {timeout ?? TimeSpan.FromSeconds(10)}");
    }

    /// <summary>
    /// Returns the first task matching the given definition key within the case (or its children),
    /// or null if none exists yet. Pass <paramref name="candidateGroup"/> to filter by group membership.
    /// </summary>
    public async Task<string?> FindTaskIdAsync(
        string caseInstanceId,
        string taskDefinitionKey,
        bool includeChildren = false,
        string? candidateGroup = null)
    {
        if (!includeChildren)
        {
            // Direct CMMN tasks only. Must query cmmn-api, not process-api: process-api's
            // caseInstanceId filter is broken for CMMN-scoped tasks — it ignores the filter
            // entirely and returns matching tasks across ALL cases (verified: querying by a
            // specific caseInstanceId returned tasks from unrelated cases too). cmmn-api's own
            // endpoint filters correctly.
            var url = $"{Cmmn}/cmmn-runtime/tasks?caseInstanceId={Uri.EscapeDataString(caseInstanceId)}&taskDefinitionKey={taskDefinitionKey}";
            if (candidateGroup is not null)
                url += $"&candidateGroup={Uri.EscapeDataString(candidateGroup)}";
            var response = await _http.GetAsync(url);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonObject>();
            var data = result?["data"]?.AsArray();
            return data is { Count: > 0 } ? data[0]!["id"]!.GetValue<string>() : null;
        }

        // Subprocess tasks: the Enterprise caseInstanceId filter is too broad (returns tasks across
        // all related cases). Go via plan items → process instances → tasks to stay case-scoped.
        foreach (var pid in await GetSubprocessIdsForCaseAsync(caseInstanceId))
        {
            var taskUrl = $"{Process}/runtime/tasks?processInstanceId={Uri.EscapeDataString(pid)}&taskDefinitionKey={taskDefinitionKey}";
            if (candidateGroup is not null)
                taskUrl += $"&candidateGroup={Uri.EscapeDataString(candidateGroup)}";
            var taskResp = await _http.GetAsync(taskUrl);
            if (!taskResp.IsSuccessStatusCode) continue;
            var taskResult = await taskResp.Content.ReadFromJsonAsync<JsonObject>();
            var taskData = taskResult?["data"]?.AsArray();
            if (taskData is { Count: > 0 }) return taskData[0]!["id"]!.GetValue<string>();
        }
        return null;
    }

    /// Returns IDs of all active BPMN subprocess instances started by process tasks in this case.
    private async Task<IEnumerable<string>> GetSubprocessIdsForCaseAsync(string caseInstanceId)
    {
        // Step 1: get all plan item instances for this case.
        var planResp = await _http.GetAsync(
            $"{Cmmn}/cmmn-runtime/plan-item-instances?caseInstanceId={Uri.EscapeDataString(caseInstanceId)}&size=100");
        if (!planResp.IsSuccessStatusCode) return [];
        var planItems = await planResp.Content.ReadFromJsonAsync<JsonObject>();

        var result = new List<string>();
        foreach (var item in planItems?["data"]?.AsArray() ?? [])
        {
            var planItemId = item?["id"]?.GetValue<string>();
            if (planItemId is null) continue;

            // Step 2: find subprocess instances whose callbackId == plan item instance ID.
            var procResp = await _http.GetAsync(
                $"{Process}/runtime/process-instances?callbackId={Uri.EscapeDataString(planItemId)}&size=10");
            if (!procResp.IsSuccessStatusCode) continue;
            var procs = await procResp.Content.ReadFromJsonAsync<JsonObject>();
            foreach (var p in procs?["data"]?.AsArray() ?? [])
            {
                var pid = p?["id"]?.GetValue<string>();
                if (pid is not null) result.Add(pid);
            }
        }
        return result;
    }


    /// <summary>
    /// Reads a named variable from a case instance. Returns the JSON node, or null if not found.
    /// </summary>
    public async Task<JsonNode?> GetCaseVariableAsync(string caseInstanceId, string variableName)
    {
        var response = await _http.GetAsync(
            $"{Cmmn}/cmmn-runtime/case-instances/{caseInstanceId}/variables/{variableName}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonNode>();
    }

    /// <summary>
    /// Terminates a case instance. Called in test teardown so completed cases remain for post-mortem.
    /// Tolerates 404 (case already ended naturally).
    /// </summary>
    public async Task TerminateCaseAsync(string caseInstanceId)
    {
        // Terminate BPMN sub-processes started by process tasks in this case first,
        // otherwise they become orphaned after the case is deleted.
        foreach (var pid in await GetSubprocessIdsForCaseAsync(caseInstanceId))
            await _http.DeleteAsync($"{Process}/runtime/process-instances/{pid}");

        var response = await _http.DeleteAsync($"{Cmmn}/cmmn-runtime/case-instances/{caseInstanceId}");
        // Tolerate 404 (already ended) and 5xx (Flowable can't terminate this state) — cleanup is best-effort.
        if (!response.IsSuccessStatusCode
            && response.StatusCode != System.Net.HttpStatusCode.NotFound
            && (int)response.StatusCode < 500)
            response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Deploys a CMMN file if no case definition with the given key is already deployed.
    /// Safe to call multiple times — only deploys when missing.
    /// </summary>
    public async Task EnsureCaseDeployedAsync(string caseKey, string cmmnFilePath)
    {
        var check = await _http.GetAsync($"{Cmmn}/cmmn-repository/case-definitions?key={caseKey}&latest=true");
        check.EnsureSuccessStatusCode();
        var body = await check.Content.ReadFromJsonAsync<JsonObject>();
        if (body?["data"]?.AsArray() is { Count: > 0 })
            return;

        await DeployFileAsync($"{Cmmn}/cmmn-repository/deployments", cmmnFilePath);
    }

    /// <summary>
    /// Deploys a BPMN file if no process definition with the given key is already deployed.
    /// Safe to call multiple times — only deploys when missing.
    /// </summary>
    public async Task EnsureProcessDeployedAsync(string processKey, string bpmnFilePath)
    {
        var check = await _http.GetAsync($"{Process}/repository/process-definitions?key={processKey}&latest=true");
        check.EnsureSuccessStatusCode();
        var body = await check.Content.ReadFromJsonAsync<JsonObject>();
        if (body?["data"]?.AsArray() is { Count: > 0 })
            return;

        await DeployFileAsync($"{Process}/repository/deployments", bpmnFilePath);
    }

    /// <summary>
    /// Creates the OAuth2 client-credentials registration a service model's "OAuth2 client"
    /// authorization refers to by key, if it doesn't already exist. This is stored as data
    /// in Flowable Work's own database (ClientRegistrationInfoEntity) — unrelated to Spring's
    /// spring.security.oauth2.client.registration.* properties — so a fresh environment has
    /// none of these and every service model relying on oauth2Client auth needs one created here.
    /// </summary>
    public async Task EnsureClientRegistrationAsync(
        string registrationKey, string clientId, string clientSecret, string tokenUri)
    {
        var check = await _http.GetAsync($"{Platform}/platform-management/client-registrations/key/{registrationKey}");
        if (check.IsSuccessStatusCode)
            return;

        var body = new
        {
            registrationKey,
            clientId,
            clientSecret,
            clientAuthenticationMethod = "client_secret_basic",
            tokenUri
        };
        var response = await _http.PostAsJsonAsync($"{Platform}/platform-management/client-registrations", body);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Returns the assignee of a task, or null if unassigned.
    /// </summary>
    public async Task<string?> GetTaskAssigneeAsync(string taskId)
    {
        var response = await _http.GetAsync($"{Process}/runtime/tasks/{taskId}");
        response.EnsureSuccessStatusCode();
        var task = await response.Content.ReadFromJsonAsync<JsonNode>();
        return task?["assignee"]?.GetValue<string>();
    }

    public async Task DeployFileAsync(string endpoint, string filePath)
    {
        await using var stream = File.OpenRead(filePath);
        var fileContent = new StreamContent(stream);
        var multipart = new MultipartFormDataContent();
        multipart.Add(fileContent, "file", Path.GetFileName(filePath));

        var response = await _http.PostAsync(endpoint, multipart);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Claims a direct CMMN task (e.g. humanTask_acceptOrder) as this client's own user, via
    /// cmmn-api directly. Use this — not <see cref="ClaimTaskAsync"/> — whenever the caller will
    /// follow up with a case-instance variable write: claiming a CMMN task through process-api
    /// returns a false 200 (it updates the shared assignee column but doesn't register the
    /// CMMN-engine involvement that the case-variables endpoint's authorization check requires),
    /// so a claim+SetCaseVariableAsync sequence 403s if routed through process-api. Mirrors
    /// Angular's claimTaskCmmn(), used specifically by acceptOrder().
    /// </summary>
    public async Task ClaimTaskCmmnAsync(string taskId)
    {
        var response = await TryClaimTaskCmmnAsync(taskId);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"ClaimTaskCmmn {taskId} failed {(int)response.StatusCode}: {error}");
        }
    }

    /// <summary>Same as <see cref="ClaimTaskCmmnAsync"/> but returns the raw response — use in
    /// authorization tests that expect a 403.</summary>
    public async Task<HttpResponseMessage> TryClaimTaskCmmnAsync(string taskId)
    {
        var body = new { action = "claim", assignee = _username };
        return await _http.PostAsJsonAsync($"{Cmmn}/cmmn-runtime/tasks/{taskId}", body);
    }

    /// <summary>
    /// Claims a task as this client's own user (candidateGroup members only — Flowable
    /// returns 403 for a user who isn't a candidate). For BPMN (process-api) tasks such as
    /// humanTask_provideIngredient. Mirrors Angular's claimTask/claimAndComplete.
    /// </summary>
    public async Task ClaimTaskAsync(string taskId)
    {
        var response = await TryClaimTaskAsync(taskId);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"ClaimTask {taskId} failed {(int)response.StatusCode}: {error}");
        }
    }

    /// <summary>
    /// Same as <see cref="ClaimTaskAsync"/> but returns the raw response instead of throwing —
    /// use this in authorization tests that expect a 403.
    /// </summary>
    public async Task<HttpResponseMessage> TryClaimTaskAsync(string taskId)
    {
        var body = new { action = "claim", assignee = _username };
        var response = await _http.PostAsJsonAsync($"{Process}/runtime/tasks/{taskId}", body);
        if (response.IsSuccessStatusCode) return response;

        var error = await response.Content.ReadAsStringAsync();
        if ((int)response.StatusCode == 403) return response;
        if ((int)response.StatusCode != 500 || !error.Contains("cmmn engine"))
            return response;

        return await _http.PostAsJsonAsync($"{Cmmn}/cmmn-runtime/tasks/{taskId}", body);
    }

    /// <summary>
    /// Completes a human task directly via Flowable REST, optionally passing variables.
    /// Does NOT claim first — callers must already be the assignee (either via
    /// <see cref="ClaimTaskAsync"/> for candidateGroup tasks, or automatic
    /// flowable:assignee="${var}" expressions). Mirrors what Angular does.
    /// </summary>
    public async Task CompleteTaskAsync(string taskId, Dictionary<string, object>? variables = null)
    {
        var body = new
        {
            action = "complete",
            variables = variables?
                .Select(kv => new { name = kv.Key, value = kv.Value })
                .ToArray() ?? []
        };

        // Try process API first; CMMN tasks require the CMMN API
        var response = await _http.PostAsJsonAsync($"{Process}/runtime/tasks/{taskId}", body);
        if (response.IsSuccessStatusCode) return;

        var error = await response.Content.ReadAsStringAsync();
        if ((int)response.StatusCode != 500 || !error.Contains("cmmn engine"))
            throw new HttpRequestException($"CompleteTask {taskId} failed {(int)response.StatusCode}: {error}");

        // Fall back to CMMN API
        var cmmnResponse = await _http.PostAsJsonAsync($"{Cmmn}/cmmn-runtime/tasks/{taskId}", body);
        if (!cmmnResponse.IsSuccessStatusCode)
        {
            var cmmnError = await cmmnResponse.Content.ReadAsStringAsync();
            throw new HttpRequestException($"CompleteTask {taskId} (cmmn) failed {(int)cmmnResponse.StatusCode}: {cmmnError}");
        }
    }

    /// <summary>
    /// Claims then completes a task in one call — mirrors Angular's claimAndComplete
    /// (used by the stockroom page).
    /// </summary>
    public async Task ClaimAndCompleteTaskAsync(string taskId, Dictionary<string, object>? variables = null)
    {
        await ClaimTaskAsync(taskId);
        await CompleteTaskAsync(taskId, variables);
    }

    /// <summary>
    /// Sets a case-scope variable. Must be called before completing a task whose entry sentry
    /// expression depends on the variable (e.g. assignedBarista for humanTask_prepareOrder).
    /// Requires the caller to already be "involved" in the case (owner, or assignee of one of
    /// its tasks) — Flowable returns 403 for an uninvolved non-admin user, which is why callers
    /// must claim a task in the case before calling this.
    /// </summary>
    public async Task SetCaseVariableAsync(string caseInstanceId, string name, object value, string type = "string")
    {
        var response = await TrySetCaseVariableAsync(caseInstanceId, name, value, type);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Same as <see cref="SetCaseVariableAsync"/> but returns the raw response instead of
    /// throwing — use this in authorization tests that expect a 403.
    /// </summary>
    public async Task<HttpResponseMessage> TrySetCaseVariableAsync(string caseInstanceId, string name, object value, string type = "string")
    {
        var body = new[] { new { name, value, type } };
        return await _http.PutAsJsonAsync($"{Cmmn}/cmmn-runtime/case-instances/{caseInstanceId}/variables", body);
    }

}
