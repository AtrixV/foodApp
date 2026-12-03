using Npgsql;
using NpgsqlTypes;

public sealed class DiaryService
{
  public static readonly (string Key, string Name)[] MealTypes =
  [
    ("breakfast", "Завтрак"),
    ("lunch", "Обед"),
    ("dinner", "Ужин"),
    ("snack1", "Перекус 1"),
    ("snack2", "Перекус 2")
  ];

  private readonly NpgsqlDataSource _dataSource;

  public DiaryService(NpgsqlDataSource dataSource)
  {
    _dataSource = dataSource;
  }

  public async Task<long> AddEntryAsync(long userId, long productId, decimal amountGrams, DateOnly date, string mealType)
  {
    if (amountGrams <= 0 || !MealTypes.Any(meal => meal.Key == mealType))
      throw new ArgumentOutOfRangeException(nameof(amountGrams), "A positive amount and supported meal type are required.");

    await using (var ensureUser = _dataSource.CreateCommand(
      "INSERT INTO users (id) VALUES ($1) ON CONFLICT (id) DO NOTHING"))
    {
      ensureUser.Parameters.AddWithValue(userId);
      await ensureUser.ExecuteNonQueryAsync();
    }

    await using var command = _dataSource.CreateCommand(
      """
      INSERT INTO diary_entries (user_id, product_id, amount_grams, entry_date, meal_type)
      VALUES ($1, $2, $3, $4, $5)
      RETURNING id
      """);
    command.Parameters.AddWithValue(userId);
    command.Parameters.AddWithValue(productId);
    command.Parameters.AddWithValue(amountGrams);
    command.Parameters.Add(new NpgsqlParameter<DateOnly> { TypedValue = date });
    command.Parameters.AddWithValue(mealType);
    return (long)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("Diary entry was not created."));
  }

  public async Task<bool> UpdateAmountAsync(long userId, long entryId, decimal amountGrams)
  {
    if (amountGrams <= 0)
      throw new ArgumentOutOfRangeException(nameof(amountGrams), "Amount must be positive.");

    await using var command = _dataSource.CreateCommand(
      """
      UPDATE diary_entries
      SET amount_grams = $1
      WHERE user_id = $2 AND id = $3
      """);
    command.Parameters.AddWithValue(amountGrams);
    command.Parameters.AddWithValue(userId);
    command.Parameters.AddWithValue(entryId);
    return await command.ExecuteNonQueryAsync() > 0;
  }

  public async Task<bool> DeleteEntryAsync(long userId, long entryId)
  {
    await using var command = _dataSource.CreateCommand(
      "DELETE FROM diary_entries WHERE user_id = $1 AND id = $2");
    command.Parameters.AddWithValue(userId);
    command.Parameters.AddWithValue(entryId);
    return await command.ExecuteNonQueryAsync() > 0;
  }

  public async Task<DailyReport> GetDailyReportAsync(long userId, DateOnly date)
  {
    var products = new List<MealProduct>();
    await using (var command = _dataSource.CreateCommand(
      """
      SELECT de.id, de.product_id, p.name, de.amount_grams, de.meal_type,
        SUM(pn.amount_per_100g * de.amount_grams / 100) FILTER (WHERE pn.nutrient_id = 11),
        SUM(pn.amount_per_100g * de.amount_grams / 100) FILTER (WHERE pn.nutrient_id = 13),
        SUM(pn.amount_per_100g * de.amount_grams / 100) FILTER (WHERE pn.nutrient_id = 14),
        SUM(pn.amount_per_100g * de.amount_grams / 100) FILTER (WHERE pn.nutrient_id = 15)
      FROM diary_entries de
      JOIN products p ON p.external_id = de.product_id
      LEFT JOIN product_nutrients pn ON pn.product_id = de.product_id
        AND pn.nutrient_id IN (11, 13, 14, 15)
      WHERE de.user_id = $1 AND de.entry_date = $2
      GROUP BY de.id, de.product_id, p.name, de.amount_grams, de.meal_type
      ORDER BY de.id
      """))
    {
      command.Parameters.AddWithValue(userId);
      command.Parameters.Add(new NpgsqlParameter<DateOnly> { TypedValue = date });
      await using var reader = await command.ExecuteReaderAsync();
      while (await reader.ReadAsync())
      {
        products.Add(new MealProduct
        {
          EntryId = reader.GetInt64(0),
          ProductId = reader.GetInt64(1),
          Name = reader.GetString(2),
          AmountGrams = reader.GetDecimal(3),
          MealType = reader.GetString(4),
          Calories = reader.IsDBNull(5) ? null : reader.GetDecimal(5),
          Proteins = reader.IsDBNull(6) ? null : reader.GetDecimal(6),
          Fats = reader.IsDBNull(7) ? null : reader.GetDecimal(7),
          Carbohydrates = reader.IsDBNull(8) ? null : reader.GetDecimal(8)
        });
      }
    }

    var meals = MealTypes.Select(meal => new MealReport
    {
      MealType = meal.Key,
      DisplayName = meal.Name,
      Products = products.Where(product => product.MealType == meal.Key).ToArray()
    }).ToArray();

    return new DailyReport { Date = date, Meals = meals };
  }

  public async Task<IReadOnlyList<NutrientReport>> GetDetailedNutritionAsync(
    long userId,
    DateOnly date,
    int? age,
    string? gender)
  {
    await using var command = _dataSource.CreateCommand(
      """
      SELECT n.id, n.name, n.unit,
        intake.amount,
        norm.amount,
        norm.source,
        norm.reference_type,
        norm.unit_basis
      FROM nutrients n
      LEFT JOIN LATERAL (
        SELECT SUM(pn.amount_per_100g * de.amount_grams / 100) AS amount
        FROM diary_entries de
        JOIN product_nutrients pn ON pn.product_id = de.product_id
        WHERE de.user_id = $1 AND de.entry_date = $2 AND pn.nutrient_id = n.id
      ) intake ON TRUE
      LEFT JOIN LATERAL (
        SELECT dn.amount, dn.source, dn.reference_type, dn.unit_basis
        FROM nutrient_daily_norms dn
        WHERE dn.nutrient_id = n.id
          AND (dn.gender IS NULL OR dn.gender = $4)
          AND (dn.age_min IS NULL OR ($3::INTEGER IS NOT NULL AND $3 >= dn.age_min))
          AND (dn.age_max IS NULL OR ($3::INTEGER IS NOT NULL AND $3 <= dn.age_max))
        ORDER BY (dn.gender IS NOT NULL) DESC,
          (dn.age_min IS NOT NULL OR dn.age_max IS NOT NULL) DESC
        LIMIT 1
      ) norm ON TRUE
      WHERE intake.amount IS NOT NULL OR norm.amount IS NOT NULL OR n.id IN (34, 83, 147)
      ORDER BY array_position(
        ARRAY[11, 12, 13, 14, 15, 18, 22, 23, 24, 25, 26, 27, 29, 56, 57, 62, 68, 74, 84, 85, 86,
          31, 32, 33, 34, 35, 36, 38, 39, 42, 43, 44, 45, 46, 47, 50, 52, 53, 55, 58, 83, 147, 148, 178, 212, 213]::INTEGER[],
        n.id)
      """);
    command.Parameters.AddWithValue(userId);
    command.Parameters.Add(new NpgsqlParameter<DateOnly> { TypedValue = date });
    command.Parameters.Add(new NpgsqlParameter<int?> { TypedValue = age });
    command.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = gender, NpgsqlDbType = NpgsqlDbType.Text });

    var result = new List<NutrientReport>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
      result.Add(new NutrientReport
      {
        NutrientId = reader.GetInt32(0),
        Name = reader.GetString(1),
        Unit = reader.IsDBNull(2) ? null : reader.GetString(2),
        Amount = reader.IsDBNull(3) ? null : reader.GetDecimal(3),
        DailyNorm = reader.IsDBNull(4) ? null : reader.GetDecimal(4),
        NormSource = reader.IsDBNull(5) ? null : reader.GetString(5),
        NormReferenceType = reader.IsDBNull(6) ? null : reader.GetString(6),
        NormUnitBasis = reader.IsDBNull(7) ? null : reader.GetString(7)
      });
    }

    return result;
  }
}
