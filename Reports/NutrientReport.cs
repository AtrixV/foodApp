public sealed class NutrientReport
{
  public int NutrientId { get; init; }
  public string Name { get; init; } = "";
  public string? Unit { get; init; }
  public decimal Amount { get; init; }
  public decimal? DailyNorm { get; init; }
  public decimal? PercentOfNorm => DailyNorm is > 0 ? Amount / DailyNorm.Value * 100m : null;
}
