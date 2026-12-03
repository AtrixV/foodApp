using Npgsql;

public sealed class ProductService
{
  private readonly NpgsqlDataSource _dataSource;

  public ProductService(NpgsqlDataSource dataSource)
  {
    _dataSource = dataSource;
  }

  public async Task<IReadOnlyList<Product>> SearchAsync(string searchText, int limit = 8)
  {
    string normalized = searchText.Trim().ToLowerInvariant();
    if (normalized.Length < 2)
      return [];

    await using var command = _dataSource.CreateCommand(
      """
      SELECT external_id, name, calories, fats, carbohydrates, proteins
      FROM products
      WHERE search_name ILIKE '%' || $1 || '%'
      ORDER BY CASE WHEN search_name = $1 THEN 0 ELSE 1 END, name
      LIMIT $2
      """);
    command.Parameters.AddWithValue(normalized);
    command.Parameters.AddWithValue(limit);

    var products = new List<Product>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
      products.Add(new Product(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetDecimal(2),
        reader.IsDBNull(3) ? null : reader.GetDecimal(3),
        reader.IsDBNull(4) ? null : reader.GetDecimal(4),
        reader.IsDBNull(5) ? null : reader.GetDecimal(5)));
    }

    return products;
  }

  public async Task<Product?> GetByIdAsync(long productId)
  {
    await using var command = _dataSource.CreateCommand(
      """
      SELECT external_id, name, calories, fats, carbohydrates, proteins
      FROM products
      WHERE external_id = $1
      """);
    command.Parameters.AddWithValue(productId);

    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync())
      return null;

    return new Product(
      reader.GetInt64(0),
      reader.GetString(1),
      reader.IsDBNull(2) ? null : reader.GetDecimal(2),
      reader.IsDBNull(3) ? null : reader.GetDecimal(3),
      reader.IsDBNull(4) ? null : reader.GetDecimal(4),
      reader.IsDBNull(5) ? null : reader.GetDecimal(5));
  }

  public async Task<IReadOnlyList<ProductNutrient>> GetNutrientsAsync(long productId)
  {
    await using var command = _dataSource.CreateCommand(
      """
      SELECT n.name, n.unit, pn.amount_per_100g
      FROM product_nutrients pn
      JOIN nutrients n ON n.id = pn.nutrient_id
      WHERE pn.product_id = $1
        AND pn.nutrient_id NOT IN (11, 13, 14, 15)
      ORDER BY n.id
      """);
    command.Parameters.AddWithValue(productId);

    var nutrients = new List<ProductNutrient>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
      nutrients.Add(new ProductNutrient(
        reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.GetDecimal(2)));
    }

    return nutrients;
  }
}
