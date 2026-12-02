using System.Text.Json.Serialization;

public sealed class FullProduct
{
  [JsonPropertyName("i")]
  public long Id { get; set; }

  [JsonPropertyName("n")]
  public string? Name { get; set; }

  [JsonPropertyName("nameS")]
  public string? SearchName { get; set; }

  [JsonPropertyName("g")]
  public long? GroupId { get; set; }

  [JsonPropertyName("c")]
  public decimal? Calories { get; set; }

  [JsonPropertyName("p")]
  public decimal? Proteins { get; set; }

  [JsonPropertyName("t")]
  public decimal? Fats { get; set; }

  [JsonPropertyName("h")]
  public decimal? Carbohydrates { get; set; }
}