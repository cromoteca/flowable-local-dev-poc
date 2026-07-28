using Xunit;

namespace FruitApi.Tests;

/// <summary>
/// Base class for Juice Bar integration tests.
/// Handles client creation, case tracking, and shared workflow helpers so individual
/// test classes focus entirely on their scenario.
/// </summary>
public abstract class JuiceBarTestBase : IAsyncLifetime
{
    protected FruitApiClient CustomerApi = null!;
    protected FruitApiClient BaristaApi  = null!;
    protected FruitApiClient ManagerApi  = null!;

    /// <summary>Admin Flowable client — for state assertions/teardown only. Bypasses
    /// candidate-group and case-involvement authorization, so never use it to perform an
    /// action a real barista/stockroom/manager user would perform in the app.</summary>
    protected FlowableTestClient Flowable = null!;

    /// <summary>Real barista1 token (password grant via the angular-app client, same as the
    /// browser) — use for every Flowable action a barista performs, so tests exercise Flowable's
    /// actual authorization checks instead of bypassing them via the admin client.</summary>
    protected FlowableTestClient BaristaFlowable = null!;

    /// <summary>Real stockroom1 token — same rationale as <see cref="BaristaFlowable"/>.</summary>
    protected FlowableTestClient StockroomFlowable = null!;

    private readonly List<string> _caseIds = new();

    public virtual async Task InitializeAsync()
    {
        CustomerApi = await FruitApiClient.ForCustomerAsync();
        BaristaApi  = await FruitApiClient.ForBaristaAsync();
        ManagerApi  = await FruitApiClient.ForManagerAsync();
        Flowable    = await FlowableTestClient.ForAdminAsync();
        BaristaFlowable   = await FlowableTestClient.ForUserAsync(TestSettings.BaristaUsername, TestSettings.BaristaPassword);
        StockroomFlowable = await FlowableTestClient.ForUserAsync(TestSettings.StockroomUsername, TestSettings.StockroomPassword);
    }

    public virtual async Task DisposeAsync()
    {
        foreach (var id in _caseIds)
            await Flowable.TerminateCaseAsync(id);
    }

    protected void TrackCase(string? caseId)
    {
        if (caseId is not null) _caseIds.Add(caseId);
    }

    // ── Workflow helpers ──────────────────────────────────────────────────────

    /// <summary>
    /// Accepts an order as the real barista1 user — claim, then set the case variable, then
    /// complete. Claim must come first: Flowable only allows case-instance variable access to
    /// users already involved in the case (e.g. the assignee of one of its tasks), and claiming
    /// is what makes the barista involved. This mirrors FlowableService.acceptOrder() in Angular.
    /// </summary>
    protected async Task AcceptOrderAsync(string caseId)
    {
        var taskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_acceptOrder"),
            timeout: TimeSpan.FromSeconds(10));
        await BaristaFlowable.ClaimTaskCmmnAsync(taskId!);
        await BaristaFlowable.SetCaseVariableAsync(caseId, "assignedBarista", TestSettings.BaristaUsername);
        await BaristaFlowable.CompleteTaskAsync(taskId!);
    }

    /// <summary>
    /// Completes the prepare-order task as the real barista1 user. No explicit claim needed —
    /// humanTask_prepareOrder uses flowable:assignee="${assignedBarista}", so it's already
    /// assigned to the barista from AcceptOrderAsync. Mirrors BaristaPage.markReady() in Angular.
    /// </summary>
    protected async Task StartPreparationAsync(string caseId)
    {
        var taskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_prepareOrder", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));
        await BaristaFlowable.CompleteTaskAsync(taskId!);
    }

    /// <summary>
    /// Requests a refill as the real barista1 user — claim, set fruitName/requestedBy, then
    /// complete the repeatable "Request Refill" CMMN task (candidateGroups="barista"). Its
    /// completion is the case's entry sentry for the refill subprocess, replacing what used to
    /// be a direct trigger of the uel_ingredientNeeded UserEventListener (which Flowable
    /// restricts to admin-only regardless of candidate group — see AuthorizationTests).
    /// Mirrors FlowableService.requestRefill() in Angular.
    /// </summary>
    protected async Task RequestRefillAsync(string caseId, string fruitName)
    {
        var taskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_requestRefill"),
            timeout: TimeSpan.FromSeconds(10));
        await BaristaFlowable.ClaimTaskCmmnAsync(taskId!);
        await BaristaFlowable.SetCaseVariableAsync(caseId, "fruitName", fruitName);
        await BaristaFlowable.SetCaseVariableAsync(caseId, "requestedBy", TestSettings.BaristaUsername);
        await BaristaFlowable.CompleteTaskAsync(taskId!);
    }

    protected async Task SetTropicalSunshineStockAsync(int mango, int pineapple, int orange)
    {
        await ManagerApi.SetStockAsync(TestData.MangoFruitId,     mango);
        await ManagerApi.SetStockAsync(TestData.PineappleFruitId, pineapple);
        await ManagerApi.SetStockAsync(TestData.OrangeFruitId,    orange);
    }
}
