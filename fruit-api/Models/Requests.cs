namespace FruitApi.Models;

public record CreateOrderRequest(
    string CustomerName,
    string CustomerEmail,
    List<OrderItemRequest> Items
);

public record OrderItemRequest(int RecipeId, int Quantity);

public record CreateRecipeRequest(
    string Name,
    string? Description,
    List<IngredientRequest> Ingredients
);

public record IngredientRequest(int FruitId, int Quantity);

