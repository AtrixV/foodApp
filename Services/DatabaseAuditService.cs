using Npgsql;

public sealed class DatabaseAuditService
{
  private readonly NpgsqlDataSource _dataSource;

  public DatabaseAuditService(NpgsqlDataSource dataSource)
  {
    _dataSource = dataSource;
  }

  public async Task RunAsync()
  {
    Console.WriteLine("Read-only database data check");
    Console.WriteLine($"Database: {new NpgsqlConnectionStringBuilder(_dataSource.ConnectionString).Database}");
    Console.WriteLine();

    await PrintCountsAsync(
    [
      ("Products", "SELECT COUNT(*) FROM products"),
      ("Nutrient definitions", "SELECT COUNT(*) FROM nutrients"),
      ("Age/sex nutrient reference norms", "SELECT COUNT(*) FROM nutrient_daily_norms"),
      ("Product nutrient values", "SELECT COUNT(*) FROM product_nutrients"),
      ("Users", "SELECT COUNT(*) FROM users"),
      ("Diary entries", "SELECT COUNT(*) FROM diary_entries")
    ]);

    Console.WriteLine();
    Console.WriteLine("Nutrient synchronization status:");
    await using (var command = _dataSource.CreateCommand(
      """
      SELECT COALESCE(s.status, 'pending'), COUNT(*)
      FROM products p
      LEFT JOIN product_nutrient_sync_status s ON s.product_id = p.external_id
      GROUP BY COALESCE(s.status, 'pending')
      ORDER BY COALESCE(s.status, 'pending')
      """))
    {
      await using var reader = await command.ExecuteReaderAsync();
      bool hasRows = false;
      while (await reader.ReadAsync())
      {
        hasRows = true;
        Console.WriteLine($"  {reader.GetString(0)}: {reader.GetInt64(1)}");
      }

      if (!hasRows)
        Console.WriteLine("  No products.");
    }

    Console.WriteLine();
    Console.WriteLine("Data quality checks:");
    await PrintCountsAsync(
    [
      ("Products without Russian names", "SELECT COUNT(*) FROM products WHERE name IS NULL OR BTRIM(name) = ''"),
      ("Nutrient values without a definition", """
        SELECT COUNT(*)
        FROM product_nutrients pn
        LEFT JOIN nutrients n ON n.id = pn.nutrient_id
        WHERE n.id IS NULL
        """),
      ("Nutrient values for missing products", """
        SELECT COUNT(*)
        FROM product_nutrients pn
        LEFT JOIN products p ON p.external_id = pn.product_id
        WHERE p.external_id IS NULL
        """),
      ("Negative nutrient values", "SELECT COUNT(*) FROM product_nutrients WHERE amount_per_100g < 0"),
      ("Products missing calories in API data", """
        SELECT COUNT(*)
        FROM products p
        LEFT JOIN product_nutrients pn ON pn.product_id = p.external_id AND pn.nutrient_id = 11
        WHERE pn.product_id IS NULL
        """),
      ("Products missing protein in API data", """
        SELECT COUNT(*)
        FROM products p
        LEFT JOIN product_nutrients pn ON pn.product_id = p.external_id AND pn.nutrient_id = 13
        WHERE pn.product_id IS NULL
        """),
      ("Products missing fat in API data", """
        SELECT COUNT(*)
        FROM products p
        LEFT JOIN product_nutrients pn ON pn.product_id = p.external_id AND pn.nutrient_id = 14
        WHERE pn.product_id IS NULL
        """),
      ("Products missing carbohydrates in API data", """
        SELECT COUNT(*)
        FROM products p
        LEFT JOIN product_nutrients pn ON pn.product_id = p.external_id AND pn.nutrient_id = 15
        WHERE pn.product_id IS NULL
        """),
      ("Diary entries with invalid amounts", "SELECT COUNT(*) FROM diary_entries WHERE amount_grams <= 0"),
      ("Diary entries with missing products", """
        SELECT COUNT(*)
        FROM diary_entries de
        LEFT JOIN products p ON p.external_id = de.product_id
        WHERE p.external_id IS NULL
        """),
      ("Diary entries with missing users", """
        SELECT COUNT(*)
        FROM diary_entries de
        LEFT JOIN users u ON u.id = de.user_id
        WHERE u.id IS NULL
        """),
      ("Unknown nutrient placeholders", "SELECT COUNT(*) FROM nutrients WHERE name LIKE 'Неизвестный нутриент %'")
    ]);

    Console.WriteLine();
    Console.WriteLine("Recent recorded product sync errors:");
    await using (var command = _dataSource.CreateCommand(
      """
      SELECT product_id, status, error, attempted_at
      FROM product_nutrient_sync_status
      WHERE error IS NOT NULL
      ORDER BY attempted_at DESC
      LIMIT 10
      """))
    {
      await using var reader = await command.ExecuteReaderAsync();
      bool hasRows = false;
      while (await reader.ReadAsync())
      {
        hasRows = true;
        Console.WriteLine(
          $"  Product {reader.GetInt64(0)} [{reader.GetString(1)}] at {reader.GetDateTime(3):u}: {reader.GetString(2)}");
      }

      if (!hasRows)
        Console.WriteLine("  None.");
    }
  }

  private async Task PrintCountsAsync((string Label, string Sql)[] checks)
  {
    foreach (var (label, sql) in checks)
    {
      await using var command = _dataSource.CreateCommand(sql);
      object? result = await command.ExecuteScalarAsync();
      Console.WriteLine($"  {label}: {Convert.ToInt64(result)}");
    }
  }
}
