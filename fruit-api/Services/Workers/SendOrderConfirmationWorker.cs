using FlowableExternalWorkerClient.Rest;
using FruitApi.Data;
using FruitApi.Models;

namespace FruitApi.Services.Workers;

public record SendOrderConfirmationInput(int OrderId, string? CustomerName, string CustomerEmail);

public class SendOrderConfirmationWorker(IServiceScopeFactory scopeFactory, ILogger<SendOrderConfirmationWorker> logger)
    : ExternalWorker<SendOrderConfirmationInput>
{
    public override string Topic => "send-order-confirmation";

    protected override async Task<List<EngineRestVariable>?> HandleAsync(SendOrderConfirmationInput input)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Notifications.Add(new Notification
        {
            OrderId        = input.OrderId,
            Type           = "OrderConfirmation",
            RecipientEmail = input.CustomerEmail,
            Message        = $"Hi {input.CustomerName}, your order #{input.OrderId} has been received. We'll notify you when it's ready!",
        });
        await db.SaveChangesAsync();
        logger.LogInformation("[NOTIFY] OrderConfirmation → {Email}", input.CustomerEmail);
        return null;
    }
}
