using System.Security.Claims;
using System.Text.Json.Serialization;
using FruitApi.Data;
using FruitApi.Models;
using FruitApi.Services;
using FruitApi.Services.Workers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<FlowableOptions>(builder.Configuration.GetSection("Flowable"));
builder.Services.AddSingleton<FlowableTokenProvider>();
builder.Services.AddTransient<BearerTokenHandler>();
builder.Services.AddHttpClient<FlowableService>((sp, client) =>
{
    var opts = sp.GetRequiredService<IOptions<FlowableOptions>>().Value;
    client.BaseAddress = new Uri(opts.BaseUrl);
})
.AddHttpMessageHandler<BearerTokenHandler>();
builder.Services.AddScoped<CaseStatusReader>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = builder.Configuration["Keycloak:Authority"];
        options.Audience = builder.Configuration["Keycloak:Audience"];
        options.RequireHttpsMetadata = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Keycloak:ValidIssuer"],
            ValidateAudience = false,
            NameClaimType = "preferred_username",
            RoleClaimType = ClaimTypes.Role
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = ctx =>
            {
                // Map Keycloak "groups" claim values as roles so [Authorize(Policy=...)] can match them
                var groups = ctx.Principal?.FindAll("groups").Select(c => c.Value).ToList() ?? [];
                var identity = (ClaimsIdentity)ctx.Principal!.Identity!;
                foreach (var g in groups)
                    identity.AddClaim(new Claim(ClaimTypes.Role, g));
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Customer",   p => p.RequireRole("customer"));
    options.AddPolicy("Barista",    p => p.RequireRole("barista"));
    options.AddPolicy("Stockroom",  p => p.RequireRole("stockroom"));
    options.AddPolicy("Manager",    p => p.RequireRole("manager"));
    options.AddPolicy("Staff",      p => p.RequireRole("barista", "stockroom", "manager"));
    options.AddPolicy("AnyUser",    p => p.RequireRole("customer", "barista", "stockroom", "manager"));
    options.AddPolicy("System",     p => p.RequireRole("system"));
});

builder.Services.AddControllers()
    .AddJsonOptions(opts =>
    {
        opts.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        opts.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.EnableAnnotations());
builder.Services.AddDbContext<AppDbContext>(opts =>
    opts.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));
builder.Services.AddScoped<IExternalWorker, AttemptClaimWorker>();
builder.Services.AddScoped<IExternalWorker, SendOrderConfirmationWorker>();
builder.Services.AddScoped<IExternalWorker, NotifyIngredientReadyWorker>();
builder.Services.AddHostedService<ExternalWorkerService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();

    if (!db.Fruits.Any())
    {
        db.Fruits.AddRange(
            new Fruit { Name = "Apple",      Color = "red",    Emoji = "🍎" },
            new Fruit { Name = "Banana",     Color = "yellow", Emoji = "🍌" },
            new Fruit { Name = "Orange",     Color = "orange", Emoji = "🍊" },
            new Fruit { Name = "Mango",      Color = "yellow", Emoji = "🥭" },
            new Fruit { Name = "Strawberry", Color = "red",    Emoji = "🍓" },
            new Fruit { Name = "Blueberry",  Color = "blue",   Emoji = "🫐" },
            new Fruit { Name = "Grapes",     Color = "purple", Emoji = "🍇" },
            new Fruit { Name = "Watermelon", Color = "green",  Emoji = "🍉" },
            new Fruit { Name = "Lemon",      Color = "yellow", Emoji = "🍋" },
            new Fruit { Name = "Cherry",     Color = "red",    Emoji = "🍒" },
            new Fruit { Name = "Peach",      Color = "orange", Emoji = "🍑" },
            new Fruit { Name = "Pineapple",  Color = "yellow", Emoji = "🍍" },
            new Fruit { Name = "Coconut",    Color = "brown",  Emoji = "🥥" },
            new Fruit { Name = "Kiwi",       Color = "green",  Emoji = "🥝" },
            new Fruit { Name = "Pear",       Color = "green",  Emoji = "🍐" }
        );
        db.SaveChanges();
    }

    if (!db.FruitStock.Any())
    {
        foreach (var fruit in db.Fruits.ToList())
            db.FruitStock.Add(new FruitStock { FruitId = fruit.Id, Quantity = 5 });
        db.SaveChanges();
    }

    if (!db.Recipes.Any())
    {
        Fruit F(string name) => db.Fruits.First(f => f.Name == name);

        db.Recipes.AddRange(
            new Recipe
            {
                Name = "Tropical Sunshine",
                Description = "A bright blend of tropical fruits",
                Ingredients =
                [
                    new RecipeIngredient { Fruit = F("Mango"),     Quantity = 2 },
                    new RecipeIngredient { Fruit = F("Pineapple"), Quantity = 1 },
                    new RecipeIngredient { Fruit = F("Orange"),    Quantity = 1 },
                ]
            },
            new Recipe
            {
                Name = "Berry Blast",
                Description = "Packed with antioxidant-rich berries",
                Ingredients =
                [
                    new RecipeIngredient { Fruit = F("Strawberry"), Quantity = 3 },
                    new RecipeIngredient { Fruit = F("Blueberry"),  Quantity = 2 },
                    new RecipeIngredient { Fruit = F("Cherry"),     Quantity = 1 },
                ]
            },
            new Recipe
            {
                Name = "Green Garden",
                Description = "Fresh and light with a citrus twist",
                Ingredients =
                [
                    new RecipeIngredient { Fruit = F("Kiwi"),  Quantity = 2 },
                    new RecipeIngredient { Fruit = F("Pear"),  Quantity = 1 },
                    new RecipeIngredient { Fruit = F("Apple"), Quantity = 1 },
                ]
            },
            new Recipe
            {
                Name = "Citrus Kick",
                Description = "Zingy and energising",
                Ingredients =
                [
                    new RecipeIngredient { Fruit = F("Lemon"),  Quantity = 2 },
                    new RecipeIngredient { Fruit = F("Orange"), Quantity = 2 },
                    new RecipeIngredient { Fruit = F("Peach"),  Quantity = 1 },
                ]
            },
            new Recipe
            {
                Name = "Coconut Dream",
                Description = "Creamy and exotic",
                Ingredients =
                [
                    new RecipeIngredient { Fruit = F("Coconut"), Quantity = 1 },
                    new RecipeIngredient { Fruit = F("Mango"),   Quantity = 2 },
                    new RecipeIngredient { Fruit = F("Banana"),  Quantity = 1 },
                ]
            }
        );
        db.SaveChanges();
    }
}

app.UseSwagger();
app.UseSwaggerUI();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();
