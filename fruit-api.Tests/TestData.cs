namespace FruitApi.Tests;

// Fruit IDs and recipe IDs as seeded in Program.cs.
// Stable as long as the seed order doesn't change (seeding is guarded by !db.Fruits.Any()).
public static class TestData
{
    public const int AppleFruitId      = 1;
    public const int OrangeFruitId     = 3;
    public const int MangoFruitId      = 4;
    public const int PineappleFruitId  = 12;

    public const int TropicalSunshineRecipeId = 1;
}
