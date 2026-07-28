using FruitApi.Data;
using FruitApi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace FruitApi.Controllers;

[ApiController]
[Route("api/stock")]
[Tags("Stock")]
public class StockController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = "Staff")]
    [SwaggerOperation(OperationId = "listStock", Summary = "Current stock levels for all fruits")]
    [ProducesResponseType(typeof(List<FruitStock>), StatusCodes.Status200OK)]
    public async Task<List<FruitStock>> ListStock()
        => await db.FruitStock.Include(s => s.Fruit).OrderBy(s => s.Fruit.Name).ToListAsync();

    [HttpPut("{fruitId}")]
    [Authorize(Policy = "Manager")]
    [SwaggerOperation(OperationId = "setStock", Summary = "Set stock level for a fruit (manager)")]
    [ProducesResponseType(typeof(FruitStock), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetStock(int fruitId, [FromBody] SetStockRequest body)
    {
        var stock = await db.FruitStock.Include(s => s.Fruit).FirstOrDefaultAsync(s => s.FruitId == fruitId);
        if (stock is null) return NotFound();
        stock.Quantity = body.Quantity;
        await db.SaveChangesAsync();
        return Ok(stock);
    }
}

public record SetStockRequest(int Quantity);
