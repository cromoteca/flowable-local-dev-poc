using FruitApi.Data;
using FruitApi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace FruitApi.Controllers;

[ApiController]
[Route("api/fruits")]
[Tags("Fruits")]
public class FruitsController : ControllerBase
{
    private readonly AppDbContext _db;

    public FruitsController(AppDbContext db) => _db = db;

    [HttpGet]
    [Authorize(Policy = "AnyUser")]
    [SwaggerOperation(OperationId = "searchFruits", Summary = "Search fruits")]
    [ProducesResponseType(typeof(FruitList), StatusCodes.Status200OK)]
    public async Task<FruitList> SearchFruits(
        [FromQuery] int start = 0,
        [FromQuery] int size = 10,
        [FromQuery] string? search = null,
        [FromQuery] string sort = "id",
        [FromQuery] string order = "asc",
        [FromQuery] string? color = null)
    {
        IQueryable<Fruit> q = _db.Fruits;

        if (!string.IsNullOrWhiteSpace(color))
            q = q.Where(f => f.Color!.ToLower() == color.Trim().ToLower());

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.ToLower();
            q = q.Where(f => f.Name!.ToLower().Contains(s) || f.Color!.ToLower().Contains(s));
        }

        q = sort.ToLowerInvariant() switch
        {
            "name"  => order.Equals("desc", StringComparison.OrdinalIgnoreCase) ? q.OrderByDescending(f => f.Name)  : q.OrderBy(f => f.Name),
            "color" => order.Equals("desc", StringComparison.OrdinalIgnoreCase) ? q.OrderByDescending(f => f.Color) : q.OrderBy(f => f.Color),
            _       => order.Equals("desc", StringComparison.OrdinalIgnoreCase) ? q.OrderByDescending(f => f.Id)    : q.OrderBy(f => f.Id),
        };

        long total = await q.LongCountAsync();
        var page   = await q.Skip(start).Take(size).ToListAsync();

        return new FruitList(page, total, start, sort.ToLowerInvariant(), order.ToLowerInvariant(), size);
    }

    [HttpPost]
    [Authorize(Policy = "Manager")]
    [SwaggerOperation(OperationId = "createFruit", Summary = "Create a fruit")]
    [ProducesResponseType(typeof(Fruit), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateFruit([FromBody] Fruit body)
    {
        var errors = Validate(body);
        if (errors.Count > 0)
            return BadRequest(BuildError(400, "Invalid input", "Validation failed", "/api/fruits", errors));

        var fruit = new Fruit { Name = body.Name, Color = body.Color, Emoji = body.Emoji };
        _db.Fruits.Add(fruit);
        await _db.SaveChangesAsync();
        return StatusCode(StatusCodes.Status201Created, fruit);
    }

    [HttpGet("{id}")]
    [Authorize(Policy = "AnyUser")]
    [SwaggerOperation(OperationId = "findFruitById", Summary = "Get a fruit by ID")]
    [ProducesResponseType(typeof(Fruit), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FindFruitById(int id)
    {
        var fruit = await _db.Fruits.FindAsync(id);
        if (fruit is null)
            return NotFound(BuildNotFound(id));
        return Ok(fruit);
    }

    [HttpPut("{id}")]
    [Authorize(Policy = "Manager")]
    [SwaggerOperation(OperationId = "updateFruit", Summary = "Update a fruit")]
    [ProducesResponseType(typeof(Fruit), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateFruit(int id, [FromBody] Fruit body)
    {
        var fruit = await _db.Fruits.FindAsync(id);
        if (fruit is null)
            return NotFound(BuildNotFound(id));

        var errors = Validate(body);
        if (errors.Count > 0)
            return BadRequest(BuildError(400, "Invalid input", "Validation failed", $"/api/fruits/{id}", errors));

        fruit.Name  = body.Name;
        fruit.Color = body.Color;
        fruit.Emoji = body.Emoji;
        await _db.SaveChangesAsync();
        return Ok(fruit);
    }

    private static List<FieldError> Validate(Fruit fruit)
    {
        var errors = new List<FieldError>();
        if (string.IsNullOrWhiteSpace(fruit.Name))
            errors.Add(new FieldError("name", "Missing required field."));
        if (string.IsNullOrWhiteSpace(fruit.Color))
            errors.Add(new FieldError("color", "Missing required field."));
        return errors;
    }

    private static ErrorResponse BuildNotFound(int id) =>
        BuildError(404, "Not found", $"Fruit with id {id} does not exist.", $"/api/fruits/{id}", []);

    private static ErrorResponse BuildError(int status, string title, string detail, string instance, List<FieldError> errors) =>
        new("about:blank", title, status, detail, instance, errors);
}
