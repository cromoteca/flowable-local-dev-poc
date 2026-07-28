using FruitApi.Models;
using Microsoft.EntityFrameworkCore;

namespace FruitApi.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Fruit> Fruits => Set<Fruit>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<RecipeIngredient> RecipeIngredients => Set<RecipeIngredient>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<RefillRequest> RefillRequests => Set<RefillRequest>();
    public DbSet<FruitStock> FruitStock => Set<FruitStock>();
    public DbSet<OrderIngredientClaim> OrderIngredientClaims => Set<OrderIngredientClaim>();
    public DbSet<Notification> Notifications => Set<Notification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FruitStock>().HasKey(s => s.FruitId);
        modelBuilder.Entity<FruitStock>()
            .HasOne(s => s.Fruit).WithMany().HasForeignKey(s => s.FruitId);
        modelBuilder.Entity<OrderIngredientClaim>()
            .HasOne(c => c.Fruit).WithMany().HasForeignKey(c => c.FruitId);
    }
}
