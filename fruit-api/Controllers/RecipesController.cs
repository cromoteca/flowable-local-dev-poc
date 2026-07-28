using FruitApi.Data;
using FruitApi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace FruitApi.Controllers;

[ApiController]
[Route("api/recipes")]
[Tags("Recipes")]
public class RecipesController : ControllerBase
{
    private readonly AppDbContext _db;

    public RecipesController(AppDbContext db) => _db = db;

    [HttpGet]
    [Authorize(Policy = "AnyUser")]
    [SwaggerOperation(OperationId = "listRecipes", Summary = "List all recipes with ingredients")]
    [ProducesResponseType(typeof(List<Recipe>), StatusCodes.Status200OK)]
    public async Task<List<Recipe>> ListRecipes()
        => await _db.Recipes
            .Include(r => r.Ingredients).ThenInclude(i => i.Fruit)
            .OrderBy(r => r.Name)
            .ToListAsync();

    [HttpGet("{id}")]
    [Authorize(Policy = "AnyUser")]
    [SwaggerOperation(OperationId = "getRecipe", Summary = "Get a recipe by ID")]
    [ProducesResponseType(typeof(Recipe), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRecipe(int id)
    {
        var recipe = await _db.Recipes
            .Include(r => r.Ingredients).ThenInclude(i => i.Fruit)
            .FirstOrDefaultAsync(r => r.Id == id);
        return recipe is null ? NotFound() : Ok(recipe);
    }

    [HttpPost]
    [Authorize(Policy = "Manager")]
    [SwaggerOperation(OperationId = "createRecipe", Summary = "Create a recipe")]
    [ProducesResponseType(typeof(Recipe), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateRecipe([FromBody] CreateRecipeRequest body)
    {
        var errors = Validate(body);
        if (errors.Count > 0)
            return BadRequest(new ErrorResponse("about:blank", "Invalid input", 400, "Validation failed", "/api/recipes", errors));

        var recipe = new Recipe
        {
            Name = body.Name,
            Description = body.Description,
            Ingredients = body.Ingredients.Select(i => new RecipeIngredient
            {
                FruitId = i.FruitId,
                Quantity = i.Quantity
            }).ToList()
        };

        _db.Recipes.Add(recipe);
        await _db.SaveChangesAsync();

        await _db.Entry(recipe).Collection(r => r.Ingredients).Query()
            .Include(i => i.Fruit).LoadAsync();

        return StatusCode(StatusCodes.Status201Created, recipe);
    }

    [HttpPut("{id}")]
    [Authorize(Policy = "Manager")]
    [SwaggerOperation(OperationId = "updateRecipe", Summary = "Update a recipe")]
    [ProducesResponseType(typeof(Recipe), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateRecipe(int id, [FromBody] CreateRecipeRequest body)
    {
        var recipe = await _db.Recipes
            .Include(r => r.Ingredients)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (recipe is null) return NotFound();

        var errors = Validate(body);
        if (errors.Count > 0)
            return BadRequest(new ErrorResponse("about:blank", "Invalid input", 400, "Validation failed", $"/api/recipes/{id}", errors));

        recipe.Name = body.Name;
        recipe.Description = body.Description;

        _db.RecipeIngredients.RemoveRange(recipe.Ingredients);
        recipe.Ingredients = body.Ingredients.Select(i => new RecipeIngredient
        {
            FruitId = i.FruitId,
            Quantity = i.Quantity
        }).ToList();

        await _db.SaveChangesAsync();

        await _db.Entry(recipe).Collection(r => r.Ingredients).Query()
            .Include(i => i.Fruit).LoadAsync();

        return Ok(recipe);
    }

    private static List<FieldError> Validate(CreateRecipeRequest r)
    {
        var errors = new List<FieldError>();
        if (string.IsNullOrWhiteSpace(r.Name))
            errors.Add(new FieldError("name", "Missing required field."));
        if (r.Ingredients is null || r.Ingredients.Count == 0)
            errors.Add(new FieldError("ingredients", "At least one ingredient is required."));
        return errors;
    }
}
