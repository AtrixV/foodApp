public sealed class MealProduct
{
  public long EntryId { get; init; }
  public long ProductId { get; init; }
  public string Name { get; init; } = "";
  public decimal AmountGrams { get; init; }
  public string MealType { get; init; } = "";
  public decimal? Calories { get; init; }
  public decimal? Proteins { get; init; }
  public decimal? Fats { get; init; }
  public decimal? Carbohydrates { get; init; }
}
