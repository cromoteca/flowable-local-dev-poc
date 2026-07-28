namespace FruitApi.Models;

public class Recipe
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public List<RecipeIngredient> Ingredients { get; set; } = new();
}

public class RecipeIngredient
{
    public int Id { get; set; }
    public int RecipeId { get; set; }
    public int FruitId { get; set; }
    public int Quantity { get; set; }
    public Fruit Fruit { get; set; } = null!;
}
