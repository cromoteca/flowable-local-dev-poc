using System.Net;
using FruitApi.Models;
using Xunit;

namespace FruitApi.Tests;

/// <summary>
/// Tests that Flowable's REST API actually enforces per-role authorization for real Keycloak
/// users (candidate-group claim restrictions, and case-instance involvement) — not just that
/// tokens are accepted. All calls here use real per-role tokens (barista1/barista2/stockroom1),
/// never the admin client, since admin bypasses these checks entirely.
/// </summary>
[Collection("FlowableDeployment")]
public class AuthorizationTests : JuiceBarTestBase
{
    private Order _order = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SetTropicalSunshineStockAsync(mango: 10, pineapple: 10, orange: 10);

        _order = await CustomerApi.PlaceOrderAsync(
            "Test Customer", "customer1@juicebar.local",
            (TestData.TropicalSunshineRecipeId, 1));
        TrackCase(_order.FlowableCaseInstanceId);
    }

    [Fact]
    public async Task ClaimAcceptOrderTask_AsStockroom_IsForbidden()
    {
        var caseId = _order.FlowableCaseInstanceId!;
        var taskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_acceptOrder"),
            timeout: TimeSpan.FromSeconds(10));

        // humanTask_acceptOrder has candidateGroups="barista" — stockroom1 is not a candidate.
        var response = await StockroomFlowable.TryClaimTaskCmmnAsync(taskId!);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ClaimProvideIngredientTask_AsBarista_UnexpectedlySucceeds_KnownGap()
    {
        var caseId = _order.FlowableCaseInstanceId!;
        await AcceptOrderAsync(caseId);
        await StartPreparationAsync(caseId);
        await BaristaApi.RequestRefillAsync(_order.Id, TestData.AppleFruitId);
        await RequestRefillAsync(caseId, "Apple"); // setup step, not under test

        var provideTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_provideIngredient", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));

        // KNOWN GAP (reported upstream, not yet resolved): humanTask_provideIngredient has
        // candidateGroups="stockroom", and cmmn-api's claim endpoint correctly rejects a
        // non-candidate (see ClaimAcceptOrderTask_AsStockroom_IsForbidden, which claims via
        // cmmn-api and gets 403 as expected) — but this task is a BPMN subprocess task, claimed
        // via process-api (TryClaimTaskAsync), and process-api's claim endpoint does NOT enforce
        // candidateGroups at all: it lets barista1 claim a stockroom-only task. This asserts the
        // actual (undesired) current behavior rather than the intended one, as a marker to revisit
        // once this is fixed — do not treat this as "working as intended".
        var response = await BaristaFlowable.TryClaimTaskAsync(provideTaskId!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SetCaseVariable_BeforeClaimingAnyTaskInCase_IsForbidden()
    {
        // Regression test for the "baristas get 403 accepting orders" bug: a barista who is a
        // candidate for the accept-order task, but has not yet claimed anything in this case,
        // is not "involved" — Flowable rejects direct case-instance variable writes from them.
        // This is exactly the state Angular's acceptOrder() was in before the fix (it wrote the
        // case variable before claiming).
        var caseId = _order.FlowableCaseInstanceId!;
        await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_acceptOrder"),
            timeout: TimeSpan.FromSeconds(10));

        var response = await BaristaFlowable.TrySetCaseVariableAsync(caseId, "assignedBarista", TestSettings.BaristaUsername);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task SetCaseVariable_AfterClaimingATaskInCase_Succeeds()
    {
        // Same scenario as above, but the barista claims the accept-order task first — this is
        // the fixed ordering (claim, then set variable, then complete). Must claim via cmmn-api
        // (ClaimTaskCmmnAsync) — claiming a CMMN task through process-api returns a false 200
        // without registering real case involvement, so the variable write would still 403.
        var caseId = _order.FlowableCaseInstanceId!;
        var taskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_acceptOrder"),
            timeout: TimeSpan.FromSeconds(10));

        await BaristaFlowable.ClaimTaskCmmnAsync(taskId!);

        var response = await BaristaFlowable.TrySetCaseVariableAsync(caseId, "assignedBarista", TestSettings.BaristaUsername);
        Assert.True(response.IsSuccessStatusCode,
            $"Expected success after claiming, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }
}
