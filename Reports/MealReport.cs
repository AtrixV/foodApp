public sealed class MealReport
{
  public string MealType { get; init; } = "";
  public string DisplayName { get; init; } = "";
  public IReadOnlyList<MealProduct> Products { get; init; } = [];
  public decimal? Calories => Total(p => p.Calories);
  public decimal? Proteins => Total(p => p.Proteins);
  public decimal? Fats => Total(p => p.Fats);
  public decimal? Carbohydrates => Total(p => p.Carbohydrates);

  private decimal? Total(Func<MealProduct, decimal?> selector)
  {
    if (Products.Count == 0)
      return 0m;

    var values = Products.Select(selector).Where(value => value.HasValue).Select(value => value!.Value).ToArray();
    return values.Length == 0 ? null : values.Sum();
  }
}
