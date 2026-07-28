using FruitApi.Models;
using Xunit;

namespace FruitApi.Tests;

/// <summary>
/// Integration tests for the ingredient claim flow.
///
/// The orderPreparation subprocess drives the flow:
///   attempt-claim (external worker) → gateway → humanTask_prepareOrder (success)
///                                             → humanTask_ingredientsUnavailable (fail, loops back)
///
/// Stock is set to a known level via PUT /api/stock/{fruitId} (manager) before each test.
/// Tropical Sunshine (recipe 1): Mango ×2, Pineapple ×1, Orange ×1.
/// </summary>
[Collection("FlowableDeployment")]
public class IngredientClaimTests : JuiceBarTestBase
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<Order> PlaceAndAcceptAsync()
    {
        var order = await CustomerApi.PlaceOrderAsync(
            "Test Customer", "customer1@juicebar.local",
            (TestData.TropicalSunshineRecipeId, 1));
        TrackCase(order.FlowableCaseInstanceId);
        await AcceptOrderAsync(order.FlowableCaseInstanceId!);
        return order;
    }

    // ── Tests ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Claim_WhenStockAvailable_AdvancesToPrepareOrderTask()
    {
        await SetTropicalSunshineStockAsync(mango: 5, pineapple: 5, orange: 5);
        var order = await PlaceAndAcceptAsync();
        var caseId = order.FlowableCaseInstanceId!;

        // Worker runs automatically — wait for it to advance to humanTask_prepareOrder.
        var taskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_prepareOrder", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));

        Assert.NotNull(taskId);

        // Stock should have been deducted: Mango -2, Pineapple -1, Orange -1.
        var stock = await ManagerApi.GetStockAsync();
        Assert.Equal(3, stock.First(s => s.FruitId == TestData.MangoFruitId).Quantity);
        Assert.Equal(4, stock.First(s => s.FruitId == TestData.PineappleFruitId).Quantity);
        Assert.Equal(4, stock.First(s => s.FruitId == TestData.OrangeFruitId).Quantity);
    }

    [Fact]
    public async Task Claim_WhenStockInsufficient_ShowsIngredientUnavailableTask()
    {
        // Mango is short (need 2, have 1).
        await SetTropicalSunshineStockAsync(mango: 1, pineapple: 5, orange: 5);
        var order = await PlaceAndAcceptAsync();
        var caseId = order.FlowableCaseInstanceId!;

        var unavailableTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_ingredientsUnavailable", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));

        Assert.NotNull(unavailableTaskId);

        // humanTask_prepareOrder must NOT exist yet.
        var prepareTaskId = await Flowable.FindTaskIdAsync(caseId, "humanTask_prepareOrder", includeChildren: true);
        Assert.Null(prepareTaskId);

        // Stock must be unchanged (nothing deducted on failed claim).
        var stock = await ManagerApi.GetStockAsync();
        Assert.Equal(1, stock.First(s => s.FruitId == TestData.MangoFruitId).Quantity);
    }

    [Fact]
    public async Task Claim_Concurrent_ExactlyOneOrderSucceeds()
    {
        // Stock has exactly 2 mangos — enough for one Tropical Sunshine (needs 2) but not two.
        await SetTropicalSunshineStockAsync(mango: 2, pineapple: 10, orange: 10);

        // Place and accept two orders simultaneously.
        // Accepts must be sequential — parallel CMMN task completions hit Flowable optimistic locking.
        var orderA = await PlaceAndAcceptAsync();
        var orderB = await PlaceAndAcceptAsync();
        var caseA = orderA.FlowableCaseInstanceId!;
        var caseB = orderB.FlowableCaseInstanceId!;

        // Give the workers time to process both claims.
        await Task.Delay(TimeSpan.FromSeconds(8));

        var prepareA     = await Flowable.FindTaskIdAsync(caseA, "humanTask_prepareOrder",           includeChildren: true);
        var prepareB     = await Flowable.FindTaskIdAsync(caseB, "humanTask_prepareOrder",           includeChildren: true);
        var unavailableA = await Flowable.FindTaskIdAsync(caseA, "humanTask_ingredientsUnavailable", includeChildren: true);
        var unavailableB = await Flowable.FindTaskIdAsync(caseB, "humanTask_ingredientsUnavailable", includeChildren: true);

        // Exactly one should have succeeded, exactly one should be waiting.
        Assert.Equal(1, new[] { prepareA,     prepareB     }.Count(t => t is not null));
        Assert.Equal(1, new[] { unavailableA, unavailableB }.Count(t => t is not null));

        // Stock should be at 0 (the winner consumed 2).
        var stock = await ManagerApi.GetStockAsync();
        Assert.Equal(0, stock.First(s => s.FruitId == TestData.MangoFruitId).Quantity);
    }

    [Fact]
    public async Task Claim_AfterRefill_RetrySucceeds()
    {
        // Mango starts short — first attempt fails.
        await SetTropicalSunshineStockAsync(mango: 0, pineapple: 5, orange: 5);
        var order = await PlaceAndAcceptAsync();
        var caseId = order.FlowableCaseInstanceId!;

        // Wait for claim to fail and show ingredients unavailable task.
        var unavailableTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_ingredientsUnavailable", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));
        Assert.NotNull(unavailableTaskId);

        // Simulate refill: barista records in API, then claims/completes the "Request Refill"
        // CMMN task in Flowable (already involved in the case from AcceptOrderAsync via
        // PlaceAndAcceptAsync) — its completion is the entry sentry for the refill subprocess.
        await BaristaApi.RequestRefillAsync(order.Id, TestData.MangoFruitId);
        await RequestRefillAsync(caseId, "Mango");

        // Stockroom claims and fulfils the task (candidateGroups="stockroom").
        var provideTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_provideIngredient", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));
        await StockroomFlowable.ClaimAndCompleteTaskAsync(provideTaskId!);

        // notify-ingredient-ready worker fires → stock +10.
        // Then barista completes the unavailable task to trigger the retry loop.
        await FlowableTestClient.PollAsync(
            async () =>
            {
                var stock = await ManagerApi.GetStockAsync();
                var mangoQty = stock.First(s => s.FruitId == TestData.MangoFruitId).Quantity;
                return mangoQty >= 2 ? mangoQty.ToString() : null;
            },
            timeout: TimeSpan.FromSeconds(15));

        // Barista completes the "Ingredients Unavailable" task → subprocess retries claim.
        // No explicit claim needed — flowable:assignee="${assignedBarista}" already assigned it.
        await BaristaFlowable.CompleteTaskAsync(unavailableTaskId!);

        // Claim should now succeed.
        var prepareTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_prepareOrder", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));
        Assert.NotNull(prepareTaskId);
    }

    [Fact]
    public async Task NotifyIngredientReady_ReplenishesStockByOneCrate()
    {
        await SetTropicalSunshineStockAsync(mango: 0, pineapple: 5, orange: 5);
        var order = await PlaceAndAcceptAsync();
        var caseId = order.FlowableCaseInstanceId!;

        // Let claim fail so the case is in a known state.
        await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_ingredientsUnavailable", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));

        var stockBefore = (await ManagerApi.GetStockAsync()).First(s => s.FruitId == TestData.MangoFruitId).Quantity;

        // Trigger refill flow.
        await BaristaApi.RequestRefillAsync(order.Id, TestData.MangoFruitId);
        await RequestRefillAsync(caseId, "Mango");

        var provideTaskId = await FlowableTestClient.PollAsync(
            () => Flowable.FindTaskIdAsync(caseId, "humanTask_provideIngredient", includeChildren: true),
            timeout: TimeSpan.FromSeconds(15));
        await StockroomFlowable.ClaimAndCompleteTaskAsync(provideTaskId!);

        // Wait for notify-ingredient-ready worker to replenish stock.
        await FlowableTestClient.PollAsync(
            async () =>
            {
                var s = await ManagerApi.GetStockAsync();
                var qty = s.First(x => x.FruitId == TestData.MangoFruitId).Quantity;
                return qty > stockBefore ? qty.ToString() : null;
            },
            timeout: TimeSpan.FromSeconds(15));

        var stockAfter = (await ManagerApi.GetStockAsync()).First(s => s.FruitId == TestData.MangoFruitId).Quantity;
        Assert.Equal(stockBefore + 10, stockAfter);
    }
}
