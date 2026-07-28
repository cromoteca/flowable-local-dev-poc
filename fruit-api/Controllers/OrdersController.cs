using FruitApi.Data;
using FruitApi.Extensions;
using FruitApi.Models;
using FruitApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace FruitApi.Controllers;

[ApiController]
[Route("api/orders")]
[Tags("Orders")]
public class OrdersController(
    AppDbContext db,
    FlowableService flowable,
    CaseStatusReader statusReader,
    ILogger<OrdersController> logger) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = "AnyUser")]
    [SwaggerOperation(OperationId = "listOrders", Summary = "List orders")]
    [ProducesResponseType(typeof(List<Order>), StatusCodes.Status200OK)]
    public async Task<List<Order>> ListOrders([FromQuery] OrderStatus? status = null)
    {
        IQueryable<Order> q = db.Orders
            .Include(o => o.Items).ThenInclude(i => i.Recipe)
            .OrderByDescending(o => o.CreatedAt);

        // Customers can only see their own orders
        if (User.IsInRole("customer"))
        {
            var email = User.CustomerEmail();
            q = q.Where(o => o.CustomerEmail.ToLower() == email.ToLower());
        }

        var orders = await q.ToListAsync();
        await statusReader.PopulateAsync(orders);

        if (status.HasValue)
            orders = orders.Where(o => o.Status == status.Value).ToList();

        return orders;
    }

    [HttpGet("{id}")]
    [Authorize(Policy = "AnyUser")]
    [SwaggerOperation(OperationId = "getOrder", Summary = "Get an order by ID")]
    [ProducesResponseType(typeof(Order), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetOrder(int id)
    {
        var order = await db.Orders
            .Include(o => o.Items).ThenInclude(i => i.Recipe).ThenInclude(r => r.Ingredients).ThenInclude(i => i.Fruit)
            .Include(o => o.RefillRequests).ThenInclude(r => r.Fruit)
            .Include(o => o.Notifications)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order is null) return NotFound();

        if (User.IsInRole("customer"))
        {
            var email = User.CustomerEmail();
            if (!order.CustomerEmail.Equals(email, StringComparison.OrdinalIgnoreCase))
                return Forbid();
        }

        await statusReader.PopulateAsync(order);
        return Ok(order);
    }

    [HttpPost]
    [Authorize(Policy = "Customer")]
    [SwaggerOperation(OperationId = "createOrder", Summary = "Place an order")]
    [ProducesResponseType(typeof(Order), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateOrder([FromBody] CreateOrderRequest body)
    {
        var errors = Validate(body);
        if (errors.Count > 0)
            return BadRequest(new ErrorResponse("about:blank", "Invalid input", 400, "Validation failed", "/api/orders", errors));

        var order = new Order
        {
            CustomerName  = body.CustomerName,
            CustomerEmail = body.CustomerEmail,
            Items = body.Items.Select(i => new OrderItem
            {
                RecipeId = i.RecipeId,
                Quantity = i.Quantity
            }).ToList()
        };

        db.Orders.Add(order);
        await db.SaveChangesAsync();

        try
        {
            order.FlowableCaseInstanceId = await flowable.StartCaseAsync(
                "juiceBarOrder", order.Id, order.CustomerName, order.CustomerEmail);
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not start Flowable case for order {OrderId}", order.Id);
        }

        return StatusCode(StatusCodes.Status201Created, order);
    }

    [HttpPost("{id}/complete")]
    [Authorize(Policy = "Customer")]
    [SwaggerOperation(OperationId = "completeOrder", Summary = "Mark order as collected")]
    [ProducesResponseType(typeof(Order), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CompleteOrder(int id)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        var email = User.CustomerEmail();
        if (!order.CustomerEmail.Equals(email, StringComparison.OrdinalIgnoreCase))
            return Forbid();

        await statusReader.PopulateAsync(order);
        if (order.Status != OrderStatus.Ready)
            return Conflict(new { message = $"Order is {order.Status}, cannot complete." });

        await TryFlowableAsync(order.FlowableCaseInstanceId, async caseId =>
        {
            var planItemId = await flowable.FindPlanItemInstanceIdAsync(caseId, "uel_collected");
            if (planItemId != null)
                await flowable.TriggerPlanItemAsync(planItemId);
        });

        return Ok(order);
    }

    [HttpPost("{id}/refill-requests")]
    [Authorize(Policy = "Barista")]
    [SwaggerOperation(OperationId = "requestRefill", Summary = "Request an ingredient refill (barista)")]
    [ProducesResponseType(typeof(RefillRequest), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RequestRefill(int id, [FromQuery] int fruitId)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        var requestedBy = User.FindFirst("preferred_username")?.Value ?? "";

        var refill = new RefillRequest
        {
            OrderId     = id,
            FruitId     = fruitId,
            RequestedBy = requestedBy
        };

        db.RefillRequests.Add(refill);
        await db.SaveChangesAsync();
        await db.Entry(refill).Reference(r => r.Fruit).LoadAsync();

        // Angular also completes the "Request Refill" CMMN task directly against Flowable —
        // this endpoint only persists the identity record in the BFF's database.

        return StatusCode(StatusCodes.Status201Created, refill);
    }

    [HttpPost("{id}/ready-notification")]
    [Authorize(Policy = "System")]
    [SwaggerOperation(OperationId = "notifyOrderReady", Summary = "Record the order-ready notification (called by the Order Preparation process)")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> NotifyOrderReady(int id)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        db.Notifications.Add(new Notification
        {
            OrderId        = order.Id,
            Type           = "OrderReady",
            RecipientEmail = order.CustomerEmail,
            Message        = $"Hi {order.CustomerName}, your order #{order.Id} is ready for collection!",
        });
        await db.SaveChangesAsync();
        logger.LogInformation("[NOTIFY] OrderReady → {Email}", order.CustomerEmail);

        return NoContent();
    }

    private async Task TryFlowableAsync(string? caseInstanceId, Func<string, Task> action)
    {
        if (string.IsNullOrEmpty(caseInstanceId)) return;
        try { await action(caseInstanceId); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Flowable call failed for case {CaseId}", caseInstanceId);
            Response.Headers["X-Flowable-Error"] = ex.Message[..Math.Min(ex.Message.Length, 500)];
        }
    }

    private static List<FieldError> Validate(CreateOrderRequest r)
    {
        var errors = new List<FieldError>();
        if (string.IsNullOrWhiteSpace(r.CustomerName))
            errors.Add(new FieldError("customerName", "Missing required field."));
        if (string.IsNullOrWhiteSpace(r.CustomerEmail))
            errors.Add(new FieldError("customerEmail", "Missing required field."));
        if (r.Items is null || r.Items.Count == 0)
            errors.Add(new FieldError("items", "At least one item is required."));
        else if (r.Items.Any(i => i.Quantity <= 0))
            errors.Add(new FieldError("items", "All quantities must be greater than zero."));
        return errors;
    }
}
