using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

public sealed class ReferenceDataImportService
{
  private static readonly Regex UnitAtEnd = new(@"\(([^()]*)\)\s*$", RegexOptions.Compiled);
  private readonly NpgsqlDataSource _dataSource;

  public ReferenceDataImportService(NpgsqlDataSource dataSource)
  {
    _dataSource = dataSource;
  }

  public async Task ImportCatalogAsync(string path)
  {
    await using var stream = File.OpenRead(path);
    using var document = await JsonDocument.ParseAsync(stream);
    if (document.RootElement.ValueKind != JsonValueKind.Array)
      throw new InvalidDataException($"Product catalog '{path}' is empty or invalid.");

    int imported = 0;
    int skipped = 0;
    foreach (var row in document.RootElement.EnumerateArray())
    {
      FullProduct? product;
      try
      {
        product = row.Deserialize<FullProduct>();
      }
      catch (JsonException exception)
      {
        Console.Error.WriteLine($"Skipping invalid catalog row: {exception.Message}");
        skipped++;
        continue;
      }

      if (product is null)
      {
        Console.Error.WriteLine("Skipping empty catalog row.");
        skipped++;
        continue;
      }

      if (product.Id <= 0 || string.IsNullOrWhiteSpace(product.Name))
      {
        Console.Error.WriteLine($"Skipping invalid catalog row (product id: {product.Id}).");
        skipped++;
        continue;
      }

      await using var command = _dataSource.CreateCommand(
        """
        INSERT INTO products
          (external_id, name, search_name, group_id, calories, proteins, fats, carbohydrates)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
        ON CONFLICT (external_id) DO UPDATE SET
          name = EXCLUDED.name,
          search_name = EXCLUDED.search_name,
          group_id = EXCLUDED.group_id,
          calories = EXCLUDED.calories,
          proteins = EXCLUDED.proteins,
          fats = EXCLUDED.fats,
          carbohydrates = EXCLUDED.carbohydrates
        """);
      command.Parameters.AddWithValue(product.Id);
      command.Parameters.AddWithValue(product.Name.Trim());
      command.Parameters.AddWithValue(
        string.IsNullOrWhiteSpace(product.SearchName) ? product.Name.Trim() : product.SearchName.Trim());
      command.Parameters.AddWithValue((object?)product.GroupId ?? DBNull.Value);
      command.Parameters.AddWithValue((object?)product.Calories ?? DBNull.Value);
      command.Parameters.AddWithValue((object?)product.Proteins ?? DBNull.Value);
      command.Parameters.AddWithValue((object?)product.Fats ?? DBNull.Value);
      command.Parameters.AddWithValue((object?)product.Carbohydrates ?? DBNull.Value);
      await command.ExecuteNonQueryAsync();
      imported++;
    }

    Console.WriteLine($"Catalog import complete: {imported} imported/upserted, {skipped} skipped.");
  }

  public async Task ImportNutrientsAsync(string path)
  {
    using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
    string? header = await reader.ReadLineAsync();
    if (header is null || !header.Trim().Equals("id,name", StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException("Nutrient CSV must start with the columns 'id,name'.");

    var nutrients = new List<(int Id, string Name, string? Unit)>();
    int lineNumber = 1;
    while (await reader.ReadLineAsync() is { } line)
    {
      lineNumber++;
      if (string.IsNullOrWhiteSpace(line))
        continue;

      List<string> columns;
      try
      {
        columns = ParseCsvLine(line);
      }
      catch (InvalidDataException exception)
      {
        throw new InvalidDataException($"Invalid nutrient CSV row {lineNumber}: {exception.Message}", exception);
      }
      if (columns.Count < 2 ||
          !int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ||
          id <= 0 ||
          string.IsNullOrWhiteSpace(columns[1]))
        throw new InvalidDataException($"Invalid nutrient CSV row {lineNumber}.");

      string name = columns[1].Trim();
      Match unitMatch = UnitAtEnd.Match(name);
      string? unit = unitMatch.Success ? unitMatch.Groups[1].Value.Trim() : null;
      if (unitMatch.Success)
        name = name[..unitMatch.Index].Trim();

      nutrients.Add((id, name, unit));
    }

    if (nutrients.Count == 0 || nutrients.Select(nutrient => nutrient.Id).Distinct().Count() != nutrients.Count)
      throw new InvalidDataException("Nutrient CSV must contain unique nutrient IDs.");

    await using var connection = await _dataSource.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    foreach (var nutrient in nutrients)
    {
      await using var command = new NpgsqlCommand(
        """
        INSERT INTO nutrients (id, name, unit)
        VALUES ($1, $2, $3)
        ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name, unit = EXCLUDED.unit
        """, connection, transaction);
      command.Parameters.AddWithValue(nutrient.Id);
      command.Parameters.AddWithValue(nutrient.Name);
      command.Parameters.AddWithValue((object?)nutrient.Unit ?? DBNull.Value);
      await command.ExecuteNonQueryAsync();
    }

    int[] retainedIds = nutrients.Select(nutrient => nutrient.Id).ToArray();
    await using (var deleteProductValues = new NpgsqlCommand(
      "DELETE FROM product_nutrients WHERE nutrient_id <> ALL($1::INTEGER[])", connection, transaction))
    {
      deleteProductValues.Parameters.AddWithValue(retainedIds);
      await deleteProductValues.ExecuteNonQueryAsync();
    }

    await using (var deleteNorms = new NpgsqlCommand(
      "DELETE FROM nutrient_daily_norms WHERE nutrient_id <> ALL($1::INTEGER[])", connection, transaction))
    {
      deleteNorms.Parameters.AddWithValue(retainedIds);
      await deleteNorms.ExecuteNonQueryAsync();
    }

    await using (var deleteDefinitions = new NpgsqlCommand(
      "DELETE FROM nutrients WHERE id <> ALL($1::INTEGER[])", connection, transaction))
    {
      deleteDefinitions.Parameters.AddWithValue(retainedIds);
      await deleteDefinitions.ExecuteNonQueryAsync();
    }

    await transaction.CommitAsync();
    Console.WriteLine(
      $"Nutrient import complete: {nutrients.Count} imported/upserted; values, norms and definitions outside this CSV were removed.");
  }

  public async Task ImportNutrientNormsAsync(string path)
  {
    using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
    string? header = await reader.ReadLineAsync();
    if (header is null ||
        !(header.Trim().Equals(
            "nutrient_id,gender,age_min,age_max,amount,reference_type,unit_basis",
            StringComparison.OrdinalIgnoreCase) ||
          header.Trim().Equals(
            "nutrient_id,gender,age_min,age_max,amount,reference_type,unit_basis,source",
            StringComparison.OrdinalIgnoreCase)))
      throw new InvalidDataException(
        "Nutrient norm CSV must start with columns " +
        "'nutrient_id,gender,age_min,age_max,amount,reference_type,unit_basis' " +
        "and may include an optional 'source' column.");

    var norms = new List<(int NutrientId, string? Gender, int? AgeMin, int? AgeMax, decimal Amount,
      string ReferenceType, string UnitBasis, string Source)>();
    int lineNumber = 1;
    while (await reader.ReadLineAsync() is { } line)
    {
      lineNumber++;
      if (string.IsNullOrWhiteSpace(line))
        continue;

      List<string> columns;
      try
      {
        columns = ParseCsvLine(line);
      }
      catch (InvalidDataException exception)
      {
        throw new InvalidDataException($"Invalid nutrient norm CSV row {lineNumber}: {exception.Message}", exception);
      }

      if (columns.Count is not (7 or 8) ||
          !int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int nutrientId) ||
          nutrientId <= 0 ||
          !TryParseOptionalInt(columns[2], out int? ageMin) ||
          !TryParseOptionalInt(columns[3], out int? ageMax) ||
          !decimal.TryParse(columns[4], NumberStyles.Number, CultureInfo.InvariantCulture, out decimal amount) ||
          amount <= 0 ||
          string.IsNullOrWhiteSpace(columns[6]))
      {
        throw new InvalidDataException($"Invalid nutrient norm CSV row {lineNumber}.");
      }

      string? gender = string.IsNullOrWhiteSpace(columns[1]) ? null : columns[1].Trim();
      if (gender is not (null or "male" or "female") ||
          (ageMin.HasValue && ageMin.Value < 0) ||
          (ageMax.HasValue && ageMax.Value < 0) ||
          (ageMin.HasValue && ageMax.HasValue && ageMin.Value > ageMax.Value))
      {
        throw new InvalidDataException($"Invalid nutrient norm CSV row {lineNumber}.");
      }

      norms.Add((
        nutrientId,
        gender,
        ageMin,
        ageMax,
        amount,
        columns[5].Trim(),
        columns[6].Trim(),
        columns.Count == 8 ? columns[7].Trim() : ""));
    }

    var duplicate = norms
      .GroupBy(norm => (norm.NutrientId, norm.Gender, norm.AgeMin, norm.AgeMax))
      .FirstOrDefault(group => group.Count() > 1);
    if (duplicate is not null)
      throw new InvalidDataException($"Nutrient norm CSV contains duplicate identity for nutrient {duplicate.Key.NutrientId}.");
    if (norms.Count == 0)
      throw new InvalidDataException("Nutrient norm CSV contains no reference values.");

    await using var connection = await _dataSource.OpenConnectionAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    int[] normNutrientIds = norms.Select(norm => norm.NutrientId).Distinct().ToArray();
    await using (var verifyIds = new NpgsqlCommand(
      "SELECT COUNT(DISTINCT id) FROM nutrients WHERE id = ANY($1::INTEGER[])", connection, transaction))
    {
      verifyIds.Parameters.AddWithValue(normNutrientIds);
      long existingIds = (long)(await verifyIds.ExecuteScalarAsync()
        ?? throw new InvalidOperationException("Could not verify nutrient norm references."));
      if (existingIds != normNutrientIds.Length)
        throw new InvalidDataException("Nutrient norm CSV contains IDs that are not present in the nutrient reference.");
    }

    await using (var clear = new NpgsqlCommand("DELETE FROM nutrient_daily_norms", connection, transaction))
      await clear.ExecuteNonQueryAsync();

    foreach (var norm in norms)
    {
      await using var command = new NpgsqlCommand(
        """
        INSERT INTO nutrient_daily_norms
          (nutrient_id, gender, age_min, age_max, amount, reference_type, unit_basis, source)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
        """, connection, transaction);
      command.Parameters.AddWithValue(norm.NutrientId);
      command.Parameters.AddWithValue((object?)norm.Gender ?? DBNull.Value);
      command.Parameters.AddWithValue((object?)norm.AgeMin ?? DBNull.Value);
      command.Parameters.AddWithValue((object?)norm.AgeMax ?? DBNull.Value);
      command.Parameters.AddWithValue(norm.Amount);
      command.Parameters.AddWithValue(norm.ReferenceType);
      command.Parameters.AddWithValue(norm.UnitBasis);
      command.Parameters.AddWithValue(norm.Source);
      await command.ExecuteNonQueryAsync();
    }

    await transaction.CommitAsync();
    Console.WriteLine($"Nutrient norm import complete: {norms.Count} loaded from CSV.");
  }

  private static bool TryParseOptionalInt(string value, out int? result)
  {
    if (string.IsNullOrWhiteSpace(value))
    {
      result = null;
      return true;
    }

    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
    {
      result = parsed;
      return true;
    }

    result = null;
    return false;
  }

  private static List<string> ParseCsvLine(string line)
  {
    var result = new List<string>();
    var value = new StringBuilder();
    bool quoted = false;

    for (int i = 0; i < line.Length; i++)
    {
      char current = line[i];
      if (current == '"')
      {
        if (quoted && i + 1 < line.Length && line[i + 1] == '"')
        {
          value.Append('"');
          i++;
        }
        else
        {
          quoted = !quoted;
        }
      }
      else if (current == ',' && !quoted)
      {
        result.Add(value.ToString());
        value.Clear();
      }
      else
      {
        value.Append(current);
      }
    }

    if (quoted)
      throw new InvalidDataException("CSV row contains an unclosed quoted field.");

    result.Add(value.ToString());
    return result;
  }
}
