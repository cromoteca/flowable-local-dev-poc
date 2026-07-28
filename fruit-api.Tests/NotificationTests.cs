using FruitApi.Models;
using Xunit;

namespace FruitApi.Tests;

/// <summary>
/// Tests for the send-order-confirmation external worker and the notify-order-ready
/// service-registry task. Both save a Notification row to the BFF's database; the row is
/// returned as part of GET /api/orders/{id} so tests verify via the standard customer endpoint.
/// </summary>
[Collection("FlowableDeployment")]
public class NotificationTests : JuiceBarTestBase
{
    [Fact]
    public async Task SendOrderConfirmation_SavesNotificationRow()
    {
        // send-order-confirmation fires automatically when the case starts (no entry criterion).
        await SetTropicalSunshineStockAsync(mango: 10, pineapple: 10, orange: 10);

        var order = await CustomerApi.PlaceOrderAsync(
            "Test Customer", "customer1@juicebar.local", (TestData.TropicalSunshineRecipeId, 1));
        TrackCase(order.FlowableCaseInstanceId);

        var updated = await FlowableTestClient.PollAsync(
            async () =>
            {
                var o = await CustomerApi.GetOrderAsync(order.Id);
                return o.Notifications.Any(n => n.Type == "OrderConfirmation") ? o : null;
            },
            timeout: TimeSpan.FromSeconds(15));

        var notification = updated.Notifications.First(n => n.Type == "OrderConfirmation");
        Assert.Equal("customer1@juicebar.local", notification.RecipientEmail);
        Assert.Contains(order.Id.ToString(), notification.Message);
    }

    [Fact]
    public async Task NotifyOrderReady_SavesNotificationRow()
    {
        // notify-order-ready fires when processTask_prepareOrder completes (StartPreparationAsync).
        await SetTropicalSunshineStockAsync(mango: 10, pineapple: 10, orange: 10);

        var order = await CustomerApi.PlaceOrderAsync(
            "Test Customer", "customer1@juicebar.local", (TestData.TropicalSunshineRecipeId, 1));
        var caseId = order.FlowableCaseInstanceId!;
        TrackCase(caseId);

        await AcceptOrderAsync(caseId);
        await StartPreparationAsync(caseId);

        var updated = await FlowableTestClient.PollAsync(
            async () =>
            {
                var o = await CustomerApi.GetOrderAsync(order.Id);
                return o.Notifications.Any(n => n.Type == "OrderReady") ? o : null;
            },
            timeout: TimeSpan.FromSeconds(15));

        var notification = updated.Notifications.First(n => n.Type == "OrderReady");
        Assert.Equal("customer1@juicebar.local", notification.RecipientEmail);
        Assert.Contains(order.Id.ToString(), notification.Message);
    }
}
