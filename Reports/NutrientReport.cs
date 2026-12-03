public sealed class NutrientReport
{
  public int NutrientId { get; init; }
  public string Name { get; init; } = "";
  public string? Unit { get; init; }
  public decimal? Amount { get; init; }
  public decimal? DailyNorm { get; set; }
  public string? NormSource { get; set; }
  public string? NormReferenceType { get; set; }
  public string? NormUnitBasis { get; set; }
  public decimal? PercentOfNorm =>
    Amount.HasValue && DailyNorm is > 0 ? Amount.Value / DailyNorm.Value * 100m : null;
}
