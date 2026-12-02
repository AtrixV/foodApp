public sealed class Product
{
  public long ProductId { get; }
  public string Name { get; }
  public decimal? Calories { get; }
  public decimal? Fats { get; }
  public decimal? Carbohydrates { get; }
  public decimal? Proteins { get; }

  public Product(long id, string name, decimal? calories, decimal? fat, decimal? carbs, decimal? protein)
  {
    ProductId = id;
    Name = name;
    Calories = calories;
    Fats = fat;
    Carbohydrates = carbs;
    Proteins = protein;
  }
}