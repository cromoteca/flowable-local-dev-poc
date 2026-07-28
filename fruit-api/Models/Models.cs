namespace FruitApi.Models;

public class Fruit
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? Color { get; set; }
    public string? Emoji { get; set; }
}

public record FruitList(List<Fruit> Data, long Total, int Start, string Sort, string Order, int Size);

public record ErrorResponse(string Type, string Title, int Status, string Detail, string Instance, List<FieldError> Errors);

public record FieldError(string Field, string Issue);
