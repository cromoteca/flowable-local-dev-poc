using FlowableExternalWorkerClient.Rest;
using FruitApi.Data;
using FruitApi.Models;
using Microsoft.EntityFrameworkCore;

namespace FruitApi.Services.Workers;

public record AttemptClaimInput(int OrderId);

public class AttemptClaimWorker(IServiceScopeFactory scopeFactory, ILogger<AttemptClaimWorker> logger)
    : ExternalWorker<AttemptClaimInput>
{
    public override string Topic => "attempt-claim";

    protected override async Task<List<EngineRestVariable>?> HandleAsync(AttemptClaimInput input)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var order = await db.Orders
            .Include(o => o.Items)
            .ThenInclude(i => i.Recipe)
            .ThenInclude(r => r.Ingredients)
            .FirstOrDefaultAsync(o => o.Id == input.OrderId)
            ?? throw new InvalidOperationException($"Order {input.OrderId} not found");

        var needed = order.Items
            .SelectMany(item => item.Recipe.Ingredients
                .Select(ing => (ing.FruitId, Required: ing.Quantity * item.Quantity)))
            .GroupBy(x => x.FruitId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Required));

        if (needed.Count == 0)
        {
            logger.LogInformation("Order {OrderId} has no ingredients — claim trivially succeeds", input.OrderId);
            return Vars(true, "");
        }

        // Atomic check-and-deduct using a serializable transaction.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var fruitIds = needed.Keys.ToList();
            var stocks = await db.FruitStock
                .Where(s => fruitIds.Contains(s.FruitId))
                .Include(s => s.Fruit)
                .ToListAsync();

            var missing = new List<string>();
            foreach (var (fruitId, required) in needed)
            {
                var stock = stocks.FirstOrDefault(s => s.FruitId == fruitId);
                var available = stock?.Quantity ?? 0;
                if (available < required)
                    missing.Add($"{stock?.Fruit.Name ?? fruitId.ToString()} (need {required}, have {available})");
            }

            if (missing.Count > 0)
            {
                await tx.RollbackAsync();
                var missingStr = string.Join(", ", missing);
                logger.LogInformation("Order {OrderId} claim failed: {Missing}", input.OrderId, missingStr);
                return Vars(false, missingStr);
            }

            foreach (var (fruitId, required) in needed)
                stocks.First(s => s.FruitId == fruitId).Quantity -= required;

            // Remove any previous claim for this order (idempotent retry).
            var existing = await db.OrderIngredientClaims.Where(c => c.OrderId == input.OrderId).ToListAsync();
            db.OrderIngredientClaims.RemoveRange(existing);

            foreach (var (fruitId, qty) in needed)
                db.OrderIngredientClaims.Add(new OrderIngredientClaim
                {
                    OrderId = input.OrderId, FruitId = fruitId, QuantityClaimed = qty
                });

            await db.SaveChangesAsync();
            await tx.CommitAsync();

            logger.LogInformation("Order {OrderId} ingredients claimed successfully", input.OrderId);
            return Vars(true, "");
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private static List<EngineRestVariable> Vars(bool claimSucceeded, string missingFruits) =>
    [
        new EngineRestVariable("claimSucceeded", "boolean", claimSucceeded),
        new EngineRestVariable("missingFruits",  "string",  missingFruits)
    ];
}
