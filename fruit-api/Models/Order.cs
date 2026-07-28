using System.ComponentModel.DataAnnotations.Schema;

namespace FruitApi.Models;

public class Order
{
    public int Id { get; set; }
    public string CustomerName { get; set; } = "";
    public string CustomerEmail { get; set; } = "";
    public string? FlowableCaseInstanceId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<OrderItem> Items { get; set; } = new();
    public List<RefillRequest> RefillRequests { get; set; } = new();
    public List<Notification> Notifications { get; set; } = new();

    // Populated at read time from Flowable — not persisted
    [NotMapped] public OrderStatus Status { get; set; } = OrderStatus.Pending;
    [NotMapped] public string? AssignedTo { get; set; }
}

public enum OrderStatus { Pending, Accepted, InPreparation, Ready, Completed, Cancelled }

public class OrderItem
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int RecipeId { get; set; }
    public int Quantity { get; set; }
    public Recipe Recipe { get; set; } = null!;

    // Populated at read time from Flowable — not persisted
    [NotMapped] public OrderItemStatus Status { get; set; } = OrderItemStatus.Pending;
}

public enum OrderItemStatus { Pending, InPreparation, Ready }

public class RefillRequest
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int FruitId { get; set; }
    public string RequestedBy { get; set; } = "";
    public string? FlowablePlanItemInstanceId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Fruit Fruit { get; set; } = null!;

    // Populated at read time from Flowable — not persisted
    [NotMapped] public RefillStatus Status { get; set; } = RefillStatus.Pending;
    [NotMapped] public string? FulfilledBy { get; set; }
    [NotMapped] public DateTime? FulfilledAt { get; set; }
}

public enum RefillStatus { Pending, Fulfilled }

public class Notification
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public string Type { get; set; } = "";
    public string RecipientEmail { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime SentAt { get; set; } = DateTime.UtcNow;
}
