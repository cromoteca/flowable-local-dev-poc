namespace FruitApi.Models;

public class FruitStock
{
    public int FruitId { get; set; }
    public Fruit Fruit { get; set; } = null!;
    public int Quantity { get; set; }
}

public class OrderIngredientClaim
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int FruitId { get; set; }
    public int QuantityClaimed { get; set; }
    public DateTime ClaimedAt { get; set; } = DateTime.UtcNow;
    public Fruit Fruit { get; set; } = null!;
}
