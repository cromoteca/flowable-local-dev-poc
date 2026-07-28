using FlowableExternalWorkerClient.Rest;
using FruitApi.Data;
using Microsoft.EntityFrameworkCore;

namespace FruitApi.Services.Workers;

public record NotifyIngredientReadyInput(string FruitName, string? RequestedBy, int? OrderId);

public class NotifyIngredientReadyWorker(IServiceScopeFactory scopeFactory, ILogger<NotifyIngredientReadyWorker> logger)
    : ExternalWorker<NotifyIngredientReadyInput>
{
    private const int RefillCrateSize = 10;

    public override string Topic => "notify-ingredient-ready";

    protected override async Task<List<EngineRestVariable>?> HandleAsync(NotifyIngredientReadyInput input)
    {
        logger.LogInformation("[NOTIFY] Ingredient ready: {Fruit} for {RequestedBy} (order {OrderId})",
            input.FruitName, input.RequestedBy, input.OrderId);

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var fruit = await db.Fruits.FirstOrDefaultAsync(f => f.Name == input.FruitName);
        if (fruit is null)
        {
            logger.LogWarning("notify-ingredient-ready: fruit '{FruitName}' not found in DB", input.FruitName);
            return null;
        }

        var stock = await db.FruitStock.FirstOrDefaultAsync(s => s.FruitId == fruit.Id);
        if (stock is not null)
        {
            stock.Quantity += RefillCrateSize;
            await db.SaveChangesAsync();
            logger.LogInformation("Stock replenished: {Fruit} +{Qty} → {Total}",
                input.FruitName, RefillCrateSize, stock.Quantity);
        }

        return null;
    }
}
