using FruitApi.Models;
using Xunit;

namespace FruitApi.Tests;

/// <summary>
/// Live integration tests for the Juice Bar Order workflow.
///
/// Requirements:
///   docker compose -f docker-compose.yml -f docker-compose.auth.yml --profile auth up
///   (fruit-api, flowable-work, postgres, postgres_api, keycloak all running)
///   The juiceBarOrder and ingredientRefill definitions must be deployed in Flowable Work.
///
/// Configure endpoints via env vars if needed:
///   FRUITAPI_URL   (default: http://localhost:8090)
///   FLOWABLE_URL   (default: http://localhost:8080)
///   KEYCLOAK_URL   (default: http://localhost:8180)
///
/// Architecture under test:
///   Customers interact via the Fruit API, a BFF for the customer views (Bearer token).
///   Staff interact with Flowable directly (simulated here via FlowableTestClient as admin).
///   Flowable is the source of truth for all lifecycle status — no status in the BFF's DB.
///
/// Tests deliberately leave completed cases in Flowable for post-mortem inspection.
/// Only still-running cases are terminated in DisposeAsync.
/// </summary>
[Collection("FlowableDeployment")]
public class JuiceBarOrderTests : JuiceBarTestBase
{
    private Order _order = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        // Ensure enough stock for the Tropical Sunshine recipe (Mango×2, Pineapple×1, Orange×1).
        await SetTropicalSunshineStockAsync(mango: 10, pineapple: 10, orange: 10);

        _order = await CustomerApi.PlaceOrderAsync(
            customerName:  "Test Customer",
            customerEmail: "customer1@juicebar.local",
            (TestData.TropicalSunshineRecipeId, 1));
        TrackCase(_order.FlowableCaseInstanceId);
    }

    // ── Case startup ─────────────────────────────────────────────────────────

    [Fact]
    public async Task PlaceOrder_StartsFlowableCaseWithCorrectVariables()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);

        var orderIdVar = await Flowable.GetCaseVariableAsync(_order.FlowableCaseInstanceId!, "orderId");
        Assert.NotNull(orderIdVar);
        Assert.Equal(_order.Id, orderIdVar!["value"]!.GetValue<int>());

        var nameVar = await Flowable.GetCaseVariableAsync(_order.FlowableCaseInstanceId!, "customerName");
        Assert.Equal("Test Customer", nameVar!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task PlaceOrder_ReturnsStatusPending_FromFlowableMilestone()
    {
        // Status comes from Flowable (CaseStatusReader) — milestone_placed is reached at case start
        var order = await CustomerApi.GetOrderAsync(_order.Id);
        Assert.Equal(OrderStatus.Pending, order.Status);
    }

    [Fact]
    public async Task PlaceOrder_CreatesAcceptOrderTask()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);
        var taskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(_order.FlowableCaseInstanceId!, "humanTask_acceptOrder"),
            timeout: TimeSpan.FromSeconds(10));
        Assert.NotNull(taskId);
    }

    // ── Staff actions via Flowable direct ─────────────────────────────────────

    [Fact]
    public async Task AcceptOrder_ViaFlowableDirect_AdvancesToAccepted()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);
        var caseId = _order.FlowableCaseInstanceId!;

        // Barista sets their identity as a case variable, then completes the task directly.
        // Angular does these two calls; here we simulate via FlowableTestClient.
        await AcceptOrderAsync(caseId);

        // CaseStatusReader reads milestones from Flowable.
        // The external worker may fire immediately so InPreparation is also acceptable.
        var order = await CustomerApi.GetOrderAsync(_order.Id);
        Assert.True(order.Status is OrderStatus.Accepted or OrderStatus.InPreparation,
            $"Expected Accepted or InPreparation but got {order.Status}");
        Assert.Equal(TestSettings.BaristaUsername, order.AssignedTo);
    }

    [Fact]
    public async Task AcceptOrder_ActivatesPrepareOrderTask()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);
        var caseId = _order.FlowableCaseInstanceId!;

        await AcceptOrderAsync(caseId);

        // humanTask_prepareOrder lives inside the orderPreparation subprocess — includeChildren required.
        // The attempt-claim worker runs first; with stock available it advances straight to this task.
        var prepareTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_prepareOrder", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));
        Assert.NotNull(prepareTaskId);
    }

    [Fact]
    public async Task StartPreparation_ViaFlowableDirect_AdvancesToInPreparation()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);
        var caseId = _order.FlowableCaseInstanceId!;

        await AcceptOrderAsync(caseId);
        // milestone_inPreparation fires when processTask_prepareOrder starts (subprocess start).
        // The claim worker advances the subprocess; InPreparation is reached before humanTask_prepareOrder appears.
        await FlowableTestClient.PollAsync(
            async () =>
            {
                var o = await CustomerApi.GetOrderAsync(_order.Id);
                return o.Status == OrderStatus.InPreparation ? o : null;
            },
            timeout: TimeSpan.FromSeconds(15));

        var order = await CustomerApi.GetOrderAsync(_order.Id);
        Assert.Equal(OrderStatus.InPreparation, order.Status);
    }

    [Fact]
    public async Task RequestRefill_StoresRecordInApi_AndCompletesRequestRefillTask()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);
        var caseId = _order.FlowableCaseInstanceId!;

        await AcceptOrderAsync(caseId);
        await StartPreparationAsync(caseId);

        // Two calls — mirrors what Angular does:
        // 1. API stores the identity record
        var refill = await BaristaApi.RequestRefillAsync(_order.Id, TestData.AppleFruitId);
        Assert.NotNull(refill);
        Assert.Equal(TestData.AppleFruitId, refill.FruitId);

        // 2. Barista claims/completes the "Request Refill" CMMN task directly in Flowable
        // (already involved from AcceptOrderAsync) — its completion is the entry sentry for
        // the refill subprocess, replacing what used to be a UEL trigger.
        await RequestRefillAsync(caseId, "Apple");

        // Stockroom task must now exist
        var provideTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_provideIngredient", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));
        Assert.NotNull(provideTaskId);
    }

    [Fact]
    public async Task FulfillRefill_StockroomCompletesViaFlowableDirect()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);
        var caseId = _order.FlowableCaseInstanceId!;

        await AcceptOrderAsync(caseId);
        await StartPreparationAsync(caseId);
        await BaristaApi.RequestRefillAsync(_order.Id, TestData.AppleFruitId);
        await RequestRefillAsync(caseId, "Apple");

        var provideTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_provideIngredient", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));

        // Stockroom claims and completes the task directly via Flowable, as the real stockroom
        // user (candidateGroups="stockroom" — Flowable rejects a claim from anyone else).
        await StockroomFlowable.ClaimAndCompleteTaskAsync(provideTaskId!);

        // Task must be gone — the sub-process advances to the external worker step
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var t = await Flowable.FindTaskIdAsync(caseId, "humanTask_provideIngredient", includeChildren: true);
            if (t is null) return;
            await Task.Delay(500);
        }
        Assert.Fail("humanTask_provideIngredient was still active 5 s after stockroom completion");
    }

    // ── Regression: assignedBarista must be a case-scope variable ────────────

    [Fact]
    public async Task AcceptOrder_SetsBaristaAsCaseVariable_PrepareTaskIsAssignedToBarista()
    {
        // Regression test: humanTask_prepareOrder uses flowable:assignee="${assignedBarista}".
        // The variable must be set at case scope BEFORE the accept task is completed,
        // otherwise Flowable throws "Unknown property used in expression: ${assignedBarista}"
        // when the sentry activates the prepare task.
        const string barista = "barista1";
        var caseId = _order.FlowableCaseInstanceId!;

        await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_acceptOrder"),
            timeout: TimeSpan.FromSeconds(10));

        var acceptTaskId = await Flowable.FindTaskIdAsync(caseId, "humanTask_acceptOrder");
        await BaristaFlowable.ClaimTaskCmmnAsync(acceptTaskId!);
        await BaristaFlowable.SetCaseVariableAsync(caseId, "assignedBarista", barista);
        await BaristaFlowable.CompleteTaskAsync(acceptTaskId!);

        var baristaVar = await Flowable.GetCaseVariableAsync(caseId, "assignedBarista");
        Assert.NotNull(baristaVar);
        Assert.Equal(barista, baristaVar!["value"]!.GetValue<string>());

        var prepareTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_prepareOrder", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));

        var assignee = await Flowable.GetTaskAssigneeAsync(prepareTaskId!);
        Assert.Equal(barista, assignee);
    }

    // ── Permission visibility ─────────────────────────────────────────────────

    [Fact]
    public async Task AcceptOrderTask_IsVisibleToBarista_NotToStockroom()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);

        await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(_order.FlowableCaseInstanceId!, "humanTask_acceptOrder"),
            timeout: TimeSpan.FromSeconds(10));

        var fromBarista = await Flowable.FindTaskIdAsync(
            _order.FlowableCaseInstanceId!, "humanTask_acceptOrder", candidateGroup: "barista");
        Assert.NotNull(fromBarista);

        var fromStockroom = await Flowable.FindTaskIdAsync(
            _order.FlowableCaseInstanceId!, "humanTask_acceptOrder", candidateGroup: "stockroom");
        Assert.Null(fromStockroom);
    }

    [Fact]
    public async Task ProvideIngredientTask_IsVisibleToStockroom_NotToBarista()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);
        var caseId = _order.FlowableCaseInstanceId!;

        await AcceptOrderAsync(caseId);
        await StartPreparationAsync(caseId);
        await BaristaApi.RequestRefillAsync(_order.Id, TestData.AppleFruitId);
        await RequestRefillAsync(caseId, "Apple");

        await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_provideIngredient", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));

        var fromStockroom = await Flowable.FindTaskIdAsync(
            caseId, "humanTask_provideIngredient", includeChildren: true, candidateGroup: "stockroom");
        Assert.NotNull(fromStockroom);

        var fromBarista = await Flowable.FindTaskIdAsync(
            caseId, "humanTask_provideIngredient", includeChildren: true, candidateGroup: "barista");
        Assert.Null(fromBarista);
    }

    // ── Refill fulfilment details ─────────────────────────────────────────────

    [Fact]
    public async Task FulfillRefill_SetsStatusFulfilledWithFulfilledBy()
    {
        // After the stockroom completes humanTask_provideIngredient and the
        // notify-ingredient-ready worker fires, GetOrder must return the refill
        // with Status=Fulfilled, FulfilledBy set to the stockroom assignee, and FulfilledAt set.
        var caseId = _order.FlowableCaseInstanceId!;

        await AcceptOrderAsync(caseId);
        await StartPreparationAsync(caseId);

        await BaristaApi.RequestRefillAsync(_order.Id, TestData.AppleFruitId);
        await RequestRefillAsync(caseId, "Apple");

        var provideTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_provideIngredient", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));

        // Claim and complete as the real stockroom user — FulfilledBy should equal this username.
        await StockroomFlowable.ClaimAndCompleteTaskAsync(provideTaskId!);

        // Wait for the notify-ingredient-ready external worker to run and complete the
        // subprocess, which marks processTask_handleRefill as completed in Flowable history.
        var order = await FlowableTestClient.PollAsync(
            async () =>
            {
                var o = await CustomerApi.GetOrderAsync(_order.Id);
                return o.RefillRequests.Any(r => r.Status == RefillStatus.Fulfilled) ? o : null;
            },
            timeout: TimeSpan.FromSeconds(15));

        var refill = order.RefillRequests.First();
        Assert.Equal(RefillStatus.Fulfilled, refill.Status);
        Assert.Equal(TestSettings.StockroomUsername, refill.FulfilledBy);
        Assert.NotNull(refill.FulfilledAt);
    }

    // ── Full happy path ───────────────────────────────────────────────────────

    [Fact]
    public async Task FullHappyPath_PlaceToCompletion()
    {
        Assert.NotNull(_order.FlowableCaseInstanceId);
        var caseId = _order.FlowableCaseInstanceId!;

        await AcceptOrderAsync(caseId);
        // StartPreparationAsync completes humanTask_prepareOrder, which is itself the entry
        // sentry for milestone_ready (no separate "mark ready" trigger needed) — so by the time
        // it returns, the order has already moved past InPreparation. That transitional state is
        // covered separately by StartPreparation_ViaFlowableDirect_AdvancesToInPreparation.
        await StartPreparationAsync(caseId);

        // Order must now be Ready — CaseStatusReader reads milestone_ready.
        await FlowableTestClient.PollAsync(
            async () =>
            {
                var o = await CustomerApi.GetOrderAsync(_order.Id);
                return o.Status == OrderStatus.Ready ? o : null;
            },
            timeout: TimeSpan.FromSeconds(10));

        // Customer collects — API triggers uel_collected
        var completed = await CustomerApi.CompleteOrderAsync(_order.Id);
        Assert.NotNull(completed.FlowableCaseInstanceId);

        // Give Flowable a moment for milestone_completed to be reached
        await FlowableTestClient.PollAsync(
            async () =>
            {
                var o = await CustomerApi.GetOrderAsync(_order.Id);
                return o.Status == OrderStatus.Completed ? o : null;
            },
            timeout: TimeSpan.FromSeconds(10));
    }
}
