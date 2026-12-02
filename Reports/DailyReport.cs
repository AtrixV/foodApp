public sealed class DailyReport
{
  public DateOnly Date { get; init; }
  public IReadOnlyList<MealReport> Meals { get; init; } = [];
  public IReadOnlyList<MealProduct> Products => Meals.SelectMany(meal => meal.Products).ToArray();
  public decimal? Calories => Total(p => p.Calories);
  public decimal? Proteins => Total(p => p.Proteins);
  public decimal? Fats => Total(p => p.Fats);
  public decimal? Carbohydrates => Total(p => p.Carbohydrates);

  private decimal? Total(Func<MealProduct, decimal?> selector)
  {
    var items = Products.ToArray();
    if (items.Length == 0)
      return 0m;

    var values = items.Select(selector).Where(value => value.HasValue).Select(value => value!.Value).ToArray();
    return values.Length == 0 ? null : values.Sum();
  }
}
