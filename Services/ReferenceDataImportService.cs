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

    int imported = 0;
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
        Console.Error.WriteLine($"Skipping invalid nutrient CSV row {lineNumber}: {exception.Message}");
        continue;
      }
      if (columns.Count < 2 ||
          !int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ||
          id <= 0 ||
          string.IsNullOrWhiteSpace(columns[1]))
      {
        Console.Error.WriteLine($"Skipping invalid nutrient CSV row {lineNumber}.");
        continue;
      }

      string name = columns[1].Trim();
      Match unitMatch = UnitAtEnd.Match(name);
      string? unit = unitMatch.Success ? unitMatch.Groups[1].Value.Trim() : null;
      if (unitMatch.Success)
        name = name[..unitMatch.Index].Trim();

      await using var command = _dataSource.CreateCommand(
        """
        INSERT INTO nutrients (id, name, unit)
        VALUES ($1, $2, $3)
        ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name, unit = EXCLUDED.unit
        """);
      command.Parameters.AddWithValue(id);
      command.Parameters.AddWithValue(name);
      command.Parameters.AddWithValue((object?)unit ?? DBNull.Value);
      await command.ExecuteNonQueryAsync();
      imported++;
    }

    Console.WriteLine($"Nutrient import complete: {imported} imported/upserted.");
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
